# Authentication

Sign-in, sign-up, password reset and SMS MFA against Entra External ID, plus Google sign-in.
Once signed in, every API call gets its access token from here.

## Where it lives

Two modules:

| Module | What |
|---|---|
| `:auth` | `AuthClient`: the platform sign-in client. Android uses MSAL native auth (`MsalAuthClient`, `MsalClientProvider`, `ActivityProvider`); iOS uses `BridgeAuthClient` → `IosAuthBridge`, implemented in Swift. Also `accessToken(scopes)` for every API call. |
| `:feature:authentication` | Screens, ViewModels, use cases, `AuthRepository` over `AuthClient`, `UserMapper` (`AuthUser` → `User`). |

- Screens: Login, Register, Verification (email code), ForgotPassword, MfaPhoneNumber, MfaCode, sharing
  `AuthScaffold`. One ViewModel, State and Intent per screen.
- Navigation: the feature doesn't know routes. ViewModels send `AuthEffect.Navigate(AuthNavEvent)` and
  `app/.../navigation/AuthNavigation.kt` maps each event to a route in the nested `AuthGraphRoute`
  (`Routes.kt`). Signing in leaves the graph as a whole; sign-out opens it again.
- DI: `feature/authentication/.../di/AuthModule.kt`, `auth/.../di/AuthClientModule.kt` (+ platform modules).
- Strings: `feature/authentication/src/commonMain/composeResources/values/strings.xml`.
  Test tags: `LoginTags.kt`, `MfaTags.kt`.
- Diagrams: `docs/azure/google-sign-in-flow.svg`, `docs/azure/api-token-flow.svg`, `docs/azure/sign-out-flow.svg`.

## Flow

```
Login ─ email + password ─► SignInStep
        ├─ SignedIn ──────────────► Home
        ├─ PhoneNumberRequired ───► MfaPhoneNumber ─► MfaCode ─► Home
        └─ CodeRequired(sentTo) ──► MfaCode ─► Home
Login ─ Google ───────────────────► Home
Register ─► Verification (emailed code) ─► Home
ForgotPassword ─► Login (resetEmailSent = true)
```

`LoginResult.toNavEvent()` turns a sign-in step into the next screen.

## Rules worth knowing

- There's no CyVault API call here: everything goes through Entra (MSAL / the Swift bridge). The backend only sees
  the token; it takes the user from the `oid` claim (`AuthUser.id`).
- **Server-side sign-out** (`POST /me/signout`, revoking refresh tokens everywhere) is in the vault's home, and must
  run before the local `signOut()` because it needs a token. Then the vault closes its `UserSession` scope.
- API scopes are `<appIdUri>/Balance.ReadWrite`, `Card.ReadWrite` and `Profile.ReadWrite`, per environment's
  Entra tenant (`CyVaultApiConfig` in `:feature:vault`). Each API service asks `AuthClient` for its own scope.
- Errors come from `AuthClient` as user-readable messages (`ShowError`); MFA failures use `ShowMfaFailed`, with
  Entra's message or the app's own.
- Changing tenant, user flows, MFA policy or app registrations is backend/Entra work (`azure-backend`), not app work.
  Check the azd tenant before any deploy.

## Terms and risk notice

The app's first screen, before sign-in. The assistant shows illustrative stock allocations, so the user must accept
that CyVault gives information and illustrations, not personal investment advice; guarantees nothing about returns or
accuracy; that every purchase or investment decision is theirs, at their own risk; and that market data can be delayed
or wrong.

> **Draft:** the terms text (`terms_*` strings in `feature/vault/.../composeResources/values/strings.xml`, one string
> per section) is a draft and **must be reviewed by a lawyer** before release.

- **Where:** the `terms` package in `:feature:vault` (not `:feature:authentication`: the vault owns the app's
  Preferences DataStore, so no build change was needed). Public screens `TermsScreen` and `TermsNoticeScreen` in
  `VaultScreens.kt`; Koin `termsModule`, included in `vaultFeatureModule`, outside the user session.
- **Flow:** `TermsRoute` is the NavHost's start (`App.kt`, `navigation/TermsNavigation.kt`). `TermsViewModel` reads
  the saved acceptance: the current version → `TermsEffect.Continue` at once, and the app replaces the terms with
  `AuthGraphRoute` (sign-in, or home through it, as before). Otherwise it shows the sections, the checkbox "I have
  read and accept the terms and the risk notice" and **Accept**, enabled only when the box is ticked. Accept saves,
  then continues the same way. There's no decline: Back on the terms leaves the app.
- **Read again:** the Assistant settings dialog's "Terms and risk notice" link opens `TermsNoticeRoute`: the same text,
  read-only, with a back arrow (`TermsViewModel` with `readOnly = true`, which never reads or saves).
- **Storage:** Jetpack DataStore, the app's existing Preferences DataStore (file `device_ids.preferences_pb`, shared
  with the device IDs and the assistant model), via `DataStoreTermsAcceptanceStore`. Keys **`terms-accepted-version`**
  (Int) and **`terms-accepted-at`** (Long, epoch milliseconds). One acceptance per device, not per user.
- **Version:** `TERMS_VERSION` in `terms/domain/model/Terms.kt` (now `1`). Raise it whenever the text changes: a saved
  version other than the current one (`IsTermsAcceptedUseCase`), no acceptance or an unreadable store shows the terms
  again.
- **Layers:** `DataStoreTermsAcceptanceStore` (`StoredTermsAcceptance`) → `TermsAcceptanceMapper` → `TermsRepository`
  (`TermsAcceptance`) → `IsTermsAcceptedUseCase` / `AcceptTermsUseCase` → `TermsSectionMapper` (`TermsSection` →
  `TermsSectionUi`) → `TermsViewModel`. Test tags: `TermsTags.kt`. The e2e `LoginPage.signIn` accepts the terms first
  on a fresh install.
- **Tests:** `DataStoreTermsAcceptanceStoreTest`, `TermsAcceptanceMapperTest`, `TermsRepositoryImplTest`,
  `TermsUseCasesTest`, `TermsSectionMapperTest`, `TermsViewModelTest`, `TermsScreenTest` (`:feature:vault`) and
  `TermsNavigationTest` (`:app`).

## Tests

`LoginViewModelTest`, `LoginViewModelForgotPasswordTest`, `RegisterViewModelTest`, `VerificationViewModelTest`,
`MfaFlowTest`, `ForgotPasswordAndMfaBackTest`, `AuthScreensTest`; fakes: `FakeAuthClient`, `AuthTestViewModels`.
