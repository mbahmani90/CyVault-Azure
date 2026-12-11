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

## Tests

`LoginViewModelTest`, `LoginViewModelForgotPasswordTest`, `RegisterViewModelTest`, `VerificationViewModelTest`,
`MfaFlowTest`, `ForgotPasswordAndMfaBackTest`, `AuthScreensTest`; fakes: `FakeAuthClient`, `AuthTestViewModels`.
