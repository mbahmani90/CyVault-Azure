# Home (vault)

The first screen after sign-in. It shows the total per currency, a paged list of balances (purchases, income,
transfers, receives), the add/edit item dialog, the transfer dialog, and a drawer with the profile photo,
Add card and sign-out. Its top bar opens the assistant.

## Where it lives

The `home/` package in `:feature:vault`
(`feature/vault/src/commonMain/kotlin/com/cypressit/cyvault/feature/vault/home/`), plus `device/` for the
device key that signs transfers and `di/UserSession.kt`.

- Public entry: `VaultHomeScreen(onAddCardClick, onAssistantClick, onSignedOut)` in `VaultScreens.kt`, mapped to
  `VaultHomeRoute`. Sign-out first leaves the screen, then closes the `UserSession` Koin scope so the next user
  starts empty.
- DI: `home/di/HomeModule.kt`, `HomePlatformModule.kt`, `device/di/*`.
- Debug-only sample balances come from `:feature:vault-debug` (`canAddSampleBalances`).
- Strings: `feature/vault/src/commonMain/composeResources/values/strings.xml`. Test tags:
  `VaultHomeTags`, `AddItemDialogTags`, `DeleteBalanceDialogTags`, `TransferDialogTags`.
- Diagrams: `docs/balance-paging-flow.svg`, `docs/transfer-signing-flow.svg`, `docs/azure/sign-out-flow.svg`.

## API

The user always comes from the token. Backend: `azure-backend/src/CyVault.Api/{Balance,Transfer,Profile,Session,Device}`.

| Call | Route | Scope |
|---|---|---|
| Balances page | `GET /me/balances?pageSize&continuationToken` | `Balance.ReadWrite` |
| Totals | `GET /me/balance-totals` | `Balance.ReadWrite` |
| Add / edit | `POST /me/balances`, `PUT /me/balances/{id}` | `Balance.ReadWrite` |
| Delete one / many | `DELETE /me/balances/{id}`, `POST /me/balance-deletions` (max 99, all or none) | `Balance.ReadWrite` |
| Transfer challenge, send | `POST /me/transfers/challenge`, `POST /me/transfers` | `Balance.ReadWrite` |
| Profile photo | `GET`/`PUT /me/avatar` (JPEG; 404 = none) | `Profile.ReadWrite` |
| Server sign-out | `POST /me/signout` (revokes refresh tokens on every device) | `Profile.ReadWrite` |
| Device enrollment | `/me/devices` | (device module) |

Transfer errors: `404` no card for that phone, `400` invalid (such as sending to your own card), `410` challenge
expired, `423` signing locked after too many wrong signatures (PSD2).

## Rules worth knowing

- **Balances are cached in Room** (`BalanceCacheDatabase`) and paged with Paging 3 + `BalanceRemoteMediator`.
  Only the screen holds the Paging handle, so it reports load state with `BalancesLoadChanged` and the ViewModel
  asks for a refresh with the `RefreshBalances` effect.
- **Totals come from the API**, not from summing loaded rows: one total per currency.
- `Balance.amount` is always positive; `type` gives the direction (`signedAmount` for totals). Transfer and Receive
  rows come only from sending money: they can be deleted, never edited.
- Every balance needs a card (`itemCardId`). Card data comes from `CardRepository` (see `cards.md`).
- **Sending money**: challenge → the user approves with a fingerprint or face (the device key signs the
  payload) → send with the signature (`SendTransferUseCase`). The device enrolls quietly when home opens.
  Device-key design, no OTP for now.
- The profile photo is cached on disk (`AvatarFileStore`); the API re-encodes uploads to 512 px.

## Screen

`VaultHomeState` is large: list and totals loading, add/edit dialog, single and multi-select delete, transfer
dialog (card, phone, amount, currency, `TransferError`), drawer and photo. Navigation goes out as effects:
`NavigateToLogin`, `NavigateToAddCard`, `NavigateToAssistant`.

## Tests

`VaultHomeViewModel{AddCard,Balance,ProfilePhoto,Selection,Transfer}Test`, `VaultHomeScreenTest`,
`TotalBalanceCardTest`, `FormatAmountTest`, `AddItemDialogTest`, `TransferDialogTest`, `BalanceApiServiceTest`,
`BalanceRepositoryImplTest`, `BalanceRemoteMediatorTest`, `BalanceCacheDaoTest`, `BalanceMapperTest`,
`DeleteBalancesUseCaseTest`, `ProfilePhoto*Test`, `SessionApiServiceTest`, `SignOutUseCaseTest`,
`DeviceRepositoryImplTest`, `UserSessionTest`. Fakes in the same test folders (`FakeBalanceRepository`,
`FakeBalanceCache`, `FakeDeviceRepository`, ...).
