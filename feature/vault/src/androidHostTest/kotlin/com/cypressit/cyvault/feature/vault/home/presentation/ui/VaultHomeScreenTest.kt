package com.cypressit.cyvault.feature.vault.home.presentation.ui

import androidx.compose.ui.test.ComposeUiTest
import androidx.compose.ui.test.ExperimentalTestApi
import androidx.compose.ui.test.assertIsDisplayed
import androidx.compose.ui.test.longClick
import androidx.compose.ui.test.onAllNodesWithTag
import androidx.compose.ui.test.onAllNodesWithText
import androidx.compose.ui.test.onFirst
import androidx.compose.ui.test.onNodeWithTag
import androidx.compose.ui.test.onNodeWithText
import androidx.compose.ui.test.performClick
import androidx.compose.ui.test.performTouchInput
import androidx.compose.ui.test.v2.runComposeUiTest
import androidx.paging.LoadState
import androidx.paging.LoadStates
import androidx.paging.PagingData
import com.cypressit.cyvault.feature.vault.card.domain.model.Card
import com.cypressit.cyvault.feature.vault.device.domain.usecase.EnrollDeviceUseCase
import com.cypressit.cyvault.feature.vault.fake.FakeAuthClient
import com.cypressit.cyvault.feature.vault.fake.FakeBalanceCache
import com.cypressit.cyvault.feature.vault.fake.FakeBalanceRepository
import com.cypressit.cyvault.feature.vault.fake.FakeCardRepository
import com.cypressit.cyvault.feature.vault.fake.FakeDeviceRepository
import com.cypressit.cyvault.feature.vault.fake.FakeProfilePhotoRepository
import com.cypressit.cyvault.feature.vault.fake.fixedTransferPromptTexts
import com.cypressit.cyvault.feature.vault.fake.succeedingSessionApi
import com.cypressit.cyvault.feature.vault.home.data.repository.AccountRepositoryImpl
import com.cypressit.cyvault.feature.vault.home.domain.debug.NoCardsForSamplesException
import com.cypressit.cyvault.feature.vault.home.domain.debug.SampleBalancesSeeder
import com.cypressit.cyvault.feature.vault.home.domain.model.Balance
import com.cypressit.cyvault.feature.vault.home.domain.model.BalanceTotals
import com.cypressit.cyvault.feature.vault.home.domain.model.BalanceType
import com.cypressit.cyvault.feature.vault.home.domain.repository.BalanceRepository
import com.cypressit.cyvault.feature.vault.home.domain.usecase.ChangeProfilePhotoUseCase
import com.cypressit.cyvault.feature.vault.home.domain.usecase.ClearProfilePhotoCacheUseCase
import com.cypressit.cyvault.feature.vault.home.domain.usecase.DeleteBalanceUseCase
import com.cypressit.cyvault.feature.vault.home.domain.usecase.DeleteBalancesUseCase
import com.cypressit.cyvault.feature.vault.home.domain.usecase.DeleteCardUseCase
import com.cypressit.cyvault.feature.vault.home.domain.usecase.GetBalancesUseCase
import com.cypressit.cyvault.feature.vault.home.domain.usecase.GetCardsUseCase
import com.cypressit.cyvault.feature.vault.home.domain.usecase.GetCurrentAccountUseCase
import com.cypressit.cyvault.feature.vault.home.domain.usecase.GetProfilePhotoUseCase
import com.cypressit.cyvault.feature.vault.home.domain.usecase.ObserveBalanceTotalsUseCase
import com.cypressit.cyvault.feature.vault.home.domain.usecase.ObserveCardsUseCase
import com.cypressit.cyvault.feature.vault.home.domain.usecase.ObserveLoadedBalanceIdsUseCase
import com.cypressit.cyvault.feature.vault.home.domain.usecase.RefreshBalanceTotalsUseCase
import com.cypressit.cyvault.feature.vault.home.domain.usecase.SaveBalanceUseCase
import com.cypressit.cyvault.feature.vault.home.domain.usecase.SendTransferUseCase
import com.cypressit.cyvault.feature.vault.home.domain.usecase.SignOutUseCase
import com.cypressit.cyvault.feature.vault.home.presentation.viewmodel.VaultHomeViewModel
import com.cypressit.cyvault.systemdesign.theme.CyTheme
import com.cypressit.cyvault.testtags.AddItemDialogTags
import com.cypressit.cyvault.testtags.DeleteBalanceDialogTags
import com.cypressit.cyvault.testtags.TransferDialogTags
import com.cypressit.cyvault.testtags.VaultHomeTags
import kotlinx.coroutines.flow.Flow
import kotlinx.coroutines.flow.flowOf
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner

/** The home screen with a real ViewModel: what it shows, and where each tap leads. */
@OptIn(ExperimentalTestApi::class) // runComposeUiTest
@RunWith(RobolectricTestRunner::class)
class VaultHomeScreenTest {

    private val visa = Card("visa", "1111", "Visa", "CGD", "+351912345678", "")
    private val cards = FakeCardRepository(cards = listOf(visa))

    private val groceries = Balance(
        id = "groceries",
        name = "Groceries",
        description = "Weekly shop",
        amount = 42.5,
        currency = "EUR",
        date = "2026-10-20T00:00:00Z",
        cardId = "visa",
        type = BalanceType.Purchase,
    )
    private val salary = Balance(
        id = "salary",
        name = "Salary",
        amount = 2000.0,
        currency = "EUR",
        date = "2026-10-01T00:00:00Z",
        cardId = "visa",
        type = BalanceType.Income,
    )
    private val sent = Balance(
        id = "sent",
        name = "",
        amount = 10.0,
        currency = "EUR",
        date = "2026-10-05T00:00:00Z",
        cardId = "visa",
        type = BalanceType.Transfer,
        counterparty = "+351912000000",
    )
    private val received = sent.copy(id = "received", type = BalanceType.Receive)

    private var addCardClicks = 0
    private var assistantClicks = 0

    private fun repository(vararg items: Balance) = FakeBalanceRepository(items.toList()).apply {
        totals.value = BalanceTotals(amounts = listOf("EUR" to 1947.5), oldestDate = "2026-10-01T00:00:00Z")
    }

    private val done = LoadState.NotLoading(endOfPaginationReached = true)

    private fun pages(
        items: List<Balance>,
        refresh: LoadState = done,
        append: LoadState,
    ): Flow<PagingData<Balance>> = flowOf(
        PagingData.from(items, sourceLoadStates = LoadStates(refresh = refresh, prepend = done, append = append)),
    )

    private fun ComposeUiTest.showHome(
        balances: BalanceRepository,
        seeder: SampleBalancesSeeder? = null,
    ) {
        val authClient = FakeAuthClient()
        val accounts = AccountRepositoryImpl(authClient, succeedingSessionApi(authClient), FakeBalanceCache())
        val photos = FakeProfilePhotoRepository()
        // Built outside setContent: a ViewModel constructed in a composable is a lint error.
        val viewModel = VaultHomeViewModel(
            getCards = GetCardsUseCase(cards),
            observeCards = ObserveCardsUseCase(cards),
            deleteCard = DeleteCardUseCase(cards),
            getCurrentAccount = GetCurrentAccountUseCase(accounts),
            signOutUser = SignOutUseCase(accounts, FakeDeviceRepository()),
            getProfilePhoto = GetProfilePhotoUseCase(photos),
            changeProfilePhoto = ChangeProfilePhotoUseCase(photos),
            clearProfilePhotoCache = ClearProfilePhotoCacheUseCase(photos),
            getBalances = GetBalancesUseCase(balances),
            observeLoadedBalanceIds = ObserveLoadedBalanceIdsUseCase(balances),
            observeBalanceTotals = ObserveBalanceTotalsUseCase(balances),
            refreshBalanceTotals = RefreshBalanceTotalsUseCase(balances),
            saveBalance = SaveBalanceUseCase(balances),
            deleteBalance = DeleteBalanceUseCase(balances),
            deleteBalances = DeleteBalancesUseCase(balances),
            sendTransfer = SendTransferUseCase(balances, FakeDeviceRepository()),
            enrollDevice = EnrollDeviceUseCase(FakeDeviceRepository()),
            transferPromptTexts = fixedTransferPromptTexts,
            sampleBalancesSeeder = seeder,
        )
        setContent {
            CyTheme(darkTheme = false) {
                VaultHomeScreen(
                    onAddCardClick = { addCardClicks++ },
                    onAssistantClick = { assistantClicks++ },
                    onSignedOut = {},
                    viewModel = viewModel,
                )
            }
        }
    }

    private fun ComposeUiTest.awaitText(text: String, substring: Boolean = false) {
        waitUntil(timeoutMillis = 5_000) {
            onAllNodesWithText(text, substring = substring).fetchSemanticsNodes().isNotEmpty()
        }
    }

    private fun ComposeUiTest.awaitTag(tag: String) {
        waitUntil(timeoutMillis = 5_000) { onAllNodesWithTag(tag).fetchSemanticsNodes().isNotEmpty() }
    }

    private fun ComposeUiTest.awaitGone(tag: String) {
        waitUntil(timeoutMillis = 5_000) { onAllNodesWithTag(tag).fetchSemanticsNodes().isEmpty() }
    }

    private fun ComposeUiTest.awaitRows() = awaitTag(VaultHomeTags.BALANCE_ROW)

    private fun ComposeUiTest.longPressRow(name: String) =
        onNodeWithText(name).performTouchInput { longClick() }

    @Test
    fun noBalances_showsTheEmptyText() = runComposeUiTest {
        // A static empty page: Paging only says the first load is done when the source says so.
        val empty = object : BalanceRepository by repository() {
            override fun balances(): Flow<PagingData<Balance>> = pages(emptyList(), append = done)
        }
        showHome(empty)

        awaitTag(VaultHomeTags.BALANCES_EMPTY_TEXT)
        onNodeWithText("No balances yet. Tap + to add one.").assertIsDisplayed()
    }

    @Test
    fun balances_showEachKindOfRowAndTheTotal() = runComposeUiTest {
        // The total waits for Paging to say the first page is done, which a static page only says when told.
        val all = object : BalanceRepository by repository() {
            override fun balances() = pages(listOf(groceries, salary, sent, received), append = done)
        }
        showHome(all)

        awaitRows()
        onNodeWithText("Groceries").assertIsDisplayed()
        onNodeWithText("Weekly shop").assertIsDisplayed()
        onNodeWithText("Salary").assertIsDisplayed()
        awaitText("1947.50", substring = true)
        onAllNodesWithText("CGD").onFirst().assertIsDisplayed()
    }

    @Test
    fun firstPageFailure_showsRetry() = runComposeUiTest {
        val failing = object : BalanceRepository by repository() {
            override fun balances(): Flow<PagingData<Balance>> = pages(
                emptyList(),
                refresh = LoadState.Error(IllegalStateException()),
                append = done,
            )
        }
        showHome(failing)

        awaitTag(VaultHomeTags.BALANCES_LOAD_FAILED_TEXT)
        onNodeWithTag(VaultHomeTags.BALANCES_RETRY_BUTTON).performClick()
    }

    @Test
    fun nextPageFailure_showsRetryUnderTheRows() = runComposeUiTest {
        val failing = object : BalanceRepository by repository() {
            override fun balances(): Flow<PagingData<Balance>> = pages(
                listOf(groceries),
                refresh = LoadState.NotLoading(endOfPaginationReached = false),
                append = LoadState.Error(IllegalStateException()),
            )
        }
        showHome(failing)

        awaitTag(VaultHomeTags.BALANCES_RETRY_BUTTON)
        onNodeWithText("Groceries").assertIsDisplayed()
    }

    @Test
    fun nextPageLoading_keepsTheRows() = runComposeUiTest {
        val loading = object : BalanceRepository by repository() {
            override fun balances(): Flow<PagingData<Balance>> = pages(
                listOf(groceries),
                refresh = LoadState.NotLoading(endOfPaginationReached = false),
                append = LoadState.Loading,
            )
        }
        showHome(loading)

        awaitRows()
        onNodeWithText("Groceries").assertIsDisplayed()
    }

    @Test
    fun assistantButton_opensTheAssistant() = runComposeUiTest {
        showHome(repository())

        onNodeWithTag(VaultHomeTags.ASSISTANT_BUTTON).performClick()

        waitUntil(timeoutMillis = 5_000) { assistantClicks == 1 }
    }

    @Test
    fun drawerCards_opensAddCard() = runComposeUiTest {
        showHome(repository())

        onNodeWithTag(VaultHomeTags.MENU_BUTTON).performClick()
        awaitText("Cards")
        onNodeWithTag(VaultHomeTags.DRAWER_CARDS_ITEM).performClick()

        waitUntil(timeoutMillis = 5_000) { addCardClicks == 1 }
    }

    @Test
    fun drawerSampleBalances_showsHowManyWereAdded() = runComposeUiTest {
        showHome(repository(), seeder = { Result.success(50) })

        onNodeWithTag(VaultHomeTags.MENU_BUTTON).performClick()
        onNodeWithText("Add 50 sample items (debug)").performClick()

        awaitText("Added 50 sample items")
    }

    @Test
    fun drawerSampleBalances_withoutACardSaysSo() = runComposeUiTest {
        showHome(repository(), seeder = { Result.failure(NoCardsForSamplesException()) })

        onNodeWithTag(VaultHomeTags.MENU_BUTTON).performClick()
        onNodeWithText("Add 50 sample items (debug)").performClick()

        awaitText("No cards yet: add one in Cards")
    }

    @Test
    fun addButton_opensTheItemDialog() = runComposeUiTest {
        showHome(repository())

        onNodeWithTag(VaultHomeTags.ADD_ITEM_BUTTON).performClick()

        awaitTag(AddItemDialogTags.DIALOG)
        onNodeWithTag(AddItemDialogTags.CANCEL_BUTTON).performClick()
        awaitGone(AddItemDialogTags.DIALOG)
    }

    @Test
    fun transferButton_opensTheTransferDialog() = runComposeUiTest {
        showHome(repository())

        onNodeWithTag(VaultHomeTags.TRANSFER_BUTTON).performClick()

        awaitTag(TransferDialogTags.DIALOG)
    }

    @Test
    fun tappingARow_opensItForEditingAndItCanBeDeleted() = runComposeUiTest {
        showHome(repository(groceries))
        awaitRows()

        onNodeWithText("Groceries").performClick()
        awaitTag(AddItemDialogTags.DIALOG)
        onNodeWithText("Delete").performClick()

        awaitTag(DeleteBalanceDialogTags.DIALOG)
        onNodeWithText("Delete balance?").assertIsDisplayed()
        onNodeWithTag(DeleteBalanceDialogTags.CONFIRM_BUTTON).performClick()

        awaitText("Balance deleted")
    }

    @Test
    fun deletingARow_canBeCancelled() = runComposeUiTest {
        showHome(repository(groceries))
        awaitRows()

        onNodeWithText("Groceries").performClick()
        awaitTag(AddItemDialogTags.DIALOG)
        onNodeWithText("Delete").performClick()
        awaitTag(DeleteBalanceDialogTags.DIALOG)
        onNodeWithTag(DeleteBalanceDialogTags.CANCEL_BUTTON).performClick()

        awaitGone(DeleteBalanceDialogTags.DIALOG)
    }

    @Test
    fun longPress_selectsAndSelectAllCountsEveryRow() = runComposeUiTest {
        showHome(repository(groceries, salary))
        awaitRows()

        longPressRow("Groceries")
        awaitText("1 selected")
        onNodeWithText("Salary").performClick()
        awaitText("2 selected")
        onNodeWithText("Salary").performClick()
        awaitText("1 selected")
        onNodeWithTag(VaultHomeTags.SELECTION_SELECT_ALL_BUTTON).performClick()

        awaitText("2 selected")
    }

    @Test
    fun selection_closeLeavesSelectionMode() = runComposeUiTest {
        showHome(repository(groceries))
        awaitRows()

        longPressRow("Groceries")
        awaitTag(VaultHomeTags.SELECTION_COUNT_TEXT)
        onNodeWithTag(VaultHomeTags.SELECTION_CLOSE_BUTTON).performClick()

        awaitGone(VaultHomeTags.SELECTION_COUNT_TEXT)
        onNodeWithTag(VaultHomeTags.MENU_BUTTON).assertIsDisplayed()
    }

    @Test
    fun selection_deleteAsksAndDeletesTheSelectedRows() = runComposeUiTest {
        showHome(repository(groceries, salary))
        awaitRows()

        longPressRow("Groceries")
        onNodeWithTag(VaultHomeTags.SELECTION_SELECT_ALL_BUTTON).performClick()
        awaitText("2 selected")
        onNodeWithTag(VaultHomeTags.SELECTION_DELETE_BUTTON).performClick()
        awaitText("Delete 2 balances?")
        onNodeWithTag(DeleteBalanceDialogTags.CONFIRM_BUTTON).performClick()

        awaitText("2 balances deleted")
    }

    @Test
    fun selection_deleteCanBeCancelled() = runComposeUiTest {
        showHome(repository(groceries))
        awaitRows()

        longPressRow("Groceries")
        onNodeWithTag(VaultHomeTags.SELECTION_DELETE_BUTTON).performClick()
        awaitText("Delete 1 balance?")
        onNodeWithTag(DeleteBalanceDialogTags.CANCEL_BUTTON).performClick()

        awaitGone(DeleteBalanceDialogTags.DIALOG)
        onNodeWithText("1 selected").assertIsDisplayed()
    }

    @Test
    fun deleteFailure_showsASnackbar() = runComposeUiTest {
        val balances = repository(groceries).apply { failingDeleteIds = setOf("groceries") }
        showHome(balances)
        awaitRows()

        longPressRow("Groceries")
        onNodeWithTag(VaultHomeTags.SELECTION_DELETE_BUTTON).performClick()
        onNodeWithTag(DeleteBalanceDialogTags.CONFIRM_BUTTON).performClick()

        awaitText("Couldn't update your balances. Please try again.")
    }
}
