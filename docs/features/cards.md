# Cards

The user's payment cards, each linked to one phone number. Transfers find the receiver's card by phone number,
and every balance belongs to a card.

## Where it lives

Not a module of its own: two packages in `:feature:vault`
(`feature/vault/src/commonMain/kotlin/com/cypressit/cyvault/feature/vault/`).

| Package | What |
|---|---|
| `card/` | Shared card data: API, DTOs, mapper, `CardRepository`, `Card`, `CardInput` rules. Home and transfers use it too. |
| `addcard/` | The cards screen: list, add dialog, details, delete, multi-select. Use cases, ViewModel, screen. |

- Public entry: `AddCardScreen(onBack, onCardSaved)` in `VaultScreens.kt`. The app maps it to `AddCardRoute`.
- DI: `card/di/CardModule.kt`, `addcard/di/AddCardModule.kt`. Repository and ViewModel are in the
  `UserSession` scope, so sign-out drops them.
- Strings: `feature/vault/src/commonMain/composeResources/values/strings.xml`. Test tags: `testtags/.../CardsTags.kt`.

## API

Scope `<appIdUri>/Card.ReadWrite`. No user id in the route: the API takes the user from the token.
Backend: `azure-backend/src/CyVault.Api/Card/`.

| Call | Route | Notes |
|---|---|---|
| List | `GET /me/cards` | `CardResponseDto`: id, last4, brand, bankName, phoneNumber, createdAt |
| Add / change | `PUT /me/cards/{id}` | `CardRequestDto`: cardNumber, phoneNumber, bankName. The app picks the id once per add, so a retry updates the same card |
| Delete | `DELETE /me/cards/{id}` | One card per request; `DeleteCardsUseCase` loops and returns the ids that went |

Errors: `409` → `PhoneNumberAlreadyLinkedException`, `400` → `InvalidCardException`.

## Rules worth knowing

- **The full card number is sent once and never stored**: the API keeps `last4` only. Never cache or log it.
- `CardInput` repeats the API's checks so Add is only enabled for valid input: 16–19 digits (no Luhn),
  bank name 1–50 chars, phone in E.164. A 9-digit Portuguese mobile gets `+351`, and `00` becomes `+`.
  Change it together with `CardFunctions` in the backend.
- `CardRepository.cards` is an in-memory `StateFlow` shared by every screen: an add here shows on home at once.
  There's no local database for cards.

## Screen

`AddCardState`: card list, add dialog fields and `saveError` (`PhoneNumberAlreadyLinked`, `InvalidCard`, `Failed`),
details dialog (`viewingCard`), single delete confirm, selection mode (`selectedCardIds`) with select-all and
bulk delete. Effects: `CardsLoadFailed`, `CardAdded`, `CardsDeleted(count)`, `CardsDeleteFailed`.

## Tests

`commonTest`/`androidHostTest`: `CardApiServiceTest`, `CardInputTest`, `AddCardViewModelTest`,
`AddCardScreenTest`, `AddCardRouteTest`; fake: `FakeCardRepository`.
