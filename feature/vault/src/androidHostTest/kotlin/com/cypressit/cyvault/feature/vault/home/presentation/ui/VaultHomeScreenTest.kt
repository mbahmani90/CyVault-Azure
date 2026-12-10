package com.cypressit.cyvault.feature.vault.home.presentation.ui

import androidx.compose.ui.test.ComposeUiTest
import androidx.compose.ui.test.ExperimentalTestApi
import androidx.compose.ui.test.assertIsDisplayed
import androidx.compose.ui.test.hasText
import androidx.compose.ui.test.longClick
import androidx.compose.ui.test.onAllNodesWithTag
import androidx.compose.ui.test.onAllNodesWithText
import androidx.compose.ui.test.onFirst
import androidx.compose.ui.test.onNodeWithTag
import androidx.compose.ui.test.onNodeWithText
import androidx.compose.ui.test.performClick
import androidx.compose.ui.test.performScrollToNode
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
import com.cypressit.cyvault.feature.vault.home.domain.model.BalanceType
import com.cypressit.cyvault.feature.vault.home.domain.repository.AccountRepository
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
import kotlin.test.assertEquals

/** The whole home screen with a real ViewModel: what it shows, and where each tap leads. */
@OptIn(ExperimentalTestApi::class) // runComposeUiTest
@RunWith(RobolectricTestRunner::class)
class VaultHomeScreenTest {

    private val visa = Card(
        id = "visa",
        last4 = "1111",
        brand = "Visa",
        bankName = "CGD",
        phoneNumber = "+351912345678",
        createdAt = "",
    )

    private val lidl = Balance(
        id = "lidl",
        name = "Lidl",
        description = "Groceries",
        amount = -25.69,
        currency = "EUR",
        date = "2026-10-20T00:00:00Z",
        cardId = "visa",
    )
    private val salary = Balance(id = "salary", name = "Salary", amount = 1500.0, currency = "EUR", cardId = "visa")
    private val sent = Balance(
        id = "sent",
        name = "",
        amount = 20.0,
        currency = "EUR",
        type = BalanceType.Transfer,
        counterparty = "+351911111111",
    )
    private val received = Balance(
        id = "received",
        name = "",
        amount = 5.0,
        currency = "EUR",
        type = BalanceType.Receive,
        counterparty = "+351922222222",
    )

    private val balances = FakeBalanceRepository()
    private val cards = FakeCardRepository(listOf(visa))
    private val authClient = FakeAuthClient()

    private var addCardClicks = 0
    private var signedOut = 0

    private fun viewModel(seeder: SampleBalancesSeeder?, repository: BalanceRepository): VaultHomeViewModel {
        val photos = FakeProfilePhotoRepository()
        val real = AccountRepositoryImpl(authClient, succeedingSessionApi(authClient), FakeBalanceCache())
        // Signs out without the server call: its mock HTTP engine never resumes on the test's main thread.
        val accounts = object : AccountRepository by real {
            override suspend fun signOut(): Result<Unit> = runCatching { authClient.signOut() }
        }
        return VaultHomeViewModel(
            getCards = GetCardsUseCase(cards),
            observeCards = ObserveCardsUseCase(cards),
            deleteCard = DeleteCardUseCase(cards),
            getCurrentAccount = GetCurrentAccountUseCase(accounts),
            signOutUser = SignOutUseCase(accounts, FakeDeviceRepository()),
            getProfilePhoto = GetProfilePhotoUseCase(photos),
            changeProfilePhoto = ChangeProfilePhotoUseCase(photos),
            clearProfilePhotoCache = ClearProfilePhotoCacheUseCase(photos),
            getBalances = GetBalancesUseCase(repository),
            observeLoadedBalanceIds = ObserveLoadedBalanceIdsUseCase(repository),
            observeBalanceTotals = ObserveBalanceTotalsUseCase(repository),
            refreshBalanceTotals = RefreshBalanceTotalsUseCase(repository),
            saveBalance = SaveBalanceUseCase(repository),
            deleteBalance = DeleteBalanceUseCase(repository),
            deleteBalances = DeleteBalancesUseCase(repository),
            sendTransfer = SendTransferUseCase(repository, FakeDeviceRepository()),
            enrollDevice = EnrollDeviceUseCase(FakeDeviceRepository()),
            transferPromptTexts = fixedTransferPromptTexts,
            sampleBalancesSeeder = seeder,
        )
    }

    private fun ComposeUiTest.show(
        seeder: SampleBalancesSeeder? = null,
        repository: BalanceRepository = balances,
    ) {
        // Built outside setContent: a ViewModel constructed in a composable is a lint error.
        val viewModel = viewModel(seeder, repository)
        setContent {
            CyTheme(darkTheme = false) {
                VaultHomeScreen(
                    onAddCardClick = { addCardClicks++ },
                    onSignedOut = { signedOut++ },
                    viewModel = viewModel,
                )
            }
        }
    }

    private fun ComposeUiTest.awaitText(text: String) {
        waitUntil(timeoutMillis = 5_000) {
            onAllNodesWithText(text, substring = true).fetchSemanticsNodes().isNotEmpty()
        }
    }

    private fun ComposeUiTest.awaitTag(tag: String) {
        waitUntil(timeoutMillis = 5_000) { onAllNodesWithTag(tag).fetchSemanticsNodes().isNotEmpty() }
    }

    /** [balances] as one page, with Paging reporting [refresh] for the first page and [append] for the next. */
    private fun pagedAs(
        list: List<Balance>,
        refresh: LoadState = LoadState.NotLoading(endOfPaginationReached = true),
        append: LoadState = LoadState.NotLoading(endOfPaginationReached = true),
    ): BalanceRepository = object : BalanceRepository by balances {
        override fun balances(): Flow<PagingData<Balance>> = flowOf(
            PagingData.from(
                list,
                sourceLoadStates = LoadStates(
                    refresh = refresh,
                    prepend = LoadState.NotLoading(endOfPaginationReached = true),
                    append = append,
                ),
            ),
        )
    }

    private fun ComposeUiTest.scrollTo(text: String) {
        onNodeWithTag(VaultHomeTags.BALANCE_LIST).performScrollToNode(hasText(text))
        onNodeWithText(text).assertIsDisplayed()
    }

    private fun ComposeUiTest.longPressRow(text: String) {
        onNodeWithText(text).performTouchInput { longClick() }
    }

    @Test
    fun showsEachKindOfBalanceWithItsCard() = runComposeUiTest {
        balances.balances = listOf(lidl, salary, sent, received)
        show()

        awaitText("Lidl")
        onNodeWithText("Groceries").assertIsDisplayed()
        onNodeWithText("Salary").assertIsDisplayed()
        onAllNodesWithText("CGD").onFirst().assertIsDisplayed()
        // Robolectric's screen is small: scroll to the lower rows before looking at them.
        scrollTo("Sent to")
        onNodeWithText("+351911111111").assertIsDisplayed()
        scrollTo("Received from")
    }

    @Test
    fun withNoBalances_showsTheEmptyText() = runComposeUiTest {
        show(repository = pagedAs(emptyList()))

        awaitTag(VaultHomeTags.BALANCES_EMPTY_TEXT)
        onNodeWithTag(VaultHomeTags.BALANCES_EMPTY_TEXT).assertIsDisplayed()
    }

    @Test
    fun aFailedFirstPage_showsRetryInsteadOfTheEmptyText() = runComposeUiTest {
        show(repository = pagedAs(emptyList(), refresh = LoadState.Error(IllegalStateException())))

        awaitTag(VaultHomeTags.BALANCES_LOAD_FAILED_TEXT)
        onNodeWithText("Couldn't load your balances.").assertIsDisplayed()
        onNodeWithTag(VaultHomeTags.BALANCES_RETRY_BUTTON).performClick()
        onNodeWithTag(VaultHomeTags.BALANCES_EMPTY_TEXT).assertDoesNotExist()
    }

    @Test
    fun aFailedNextPage_showsRetryUnderTheRows() = runComposeUiTest {
        show(repository = pagedAs(listOf(lidl), append = LoadState.Error(IllegalStateException())))

        awaitTag(VaultHomeTags.BALANCES_RETRY_BUTTON)
        onNodeWithText("Lidl").assertIsDisplayed()
        onNodeWithTag(VaultHomeTags.BALANCES_RETRY_BUTTON).performClick()
    }

    @Test
    fun whileTheNextPageLoads_noRetryShows() = runComposeUiTest {
        show(repository = pagedAs(listOf(lidl), append = LoadState.Loading))

        awaitText("Lidl")
        onNodeWithTag(VaultHomeTags.BALANCES_RETRY_BUTTON).assertDoesNotExist()
    }

    @Test
    fun longPress_startsSelectionAndDeletesTheSelectedBalances() = runComposeUiTest {
        balances.balances = listOf(lidl, salary)
        show()
        awaitText("Lidl")

        longPressRow("Lidl")
        awaitTag(VaultHomeTags.SELECTION_COUNT_TEXT)
        onNodeWithText("1 selected").assertIsDisplayed()

        onNodeWithTag(VaultHomeTags.SELECTION_SELECT_ALL_BUTTON).performClick()
        awaitText("2 selected")

        onNodeWithTag(VaultHomeTags.SELECTION_DELETE_BUTTON).performClick()
        awaitText("Delete 2 balances?")
        onNodeWithTag(DeleteBalanceDialogTags.CONFIRM_BUTTON).performClick()

        awaitText("2 balances deleted")
        assertEquals(listOf("lidl", "salary"), balances.deletedIds.sorted())
    }

    @Test
    fun selection_canBeClosedAndItsDeleteCancelled() = runComposeUiTest {
        balances.balances = listOf(lidl, salary)
        show()
        awaitText("Lidl")

        longPressRow("Lidl")
        awaitTag(VaultHomeTags.SELECTION_DELETE_BUTTON)
        onNodeWithTag(VaultHomeTags.SELECTION_DELETE_BUTTON).performClick()
        awaitTag(DeleteBalanceDialogTags.DIALOG)
        onNodeWithTag(DeleteBalanceDialogTags.CANCEL_BUTTON).performClick()
        waitForIdle()
        onNodeWithTag(DeleteBalanceDialogTags.DIALOG).assertDoesNotExist()

        onNodeWithTag(VaultHomeTags.SELECTION_CLOSE_BUTTON).performClick()
        awaitTag(VaultHomeTags.MENU_BUTTON)
        onNodeWithTag(VaultHomeTags.SELECTION_COUNT_TEXT).assertDoesNotExist()
        assertEquals(emptyList(), balances.deletedIds)
    }

    @Test
    fun tap_opensTheEditorWhichCanDeleteTheBalance() = runComposeUiTest {
        balances.balances = listOf(lidl)
        show()
        awaitText("Lidl")

        onNodeWithText("Lidl").performClick()
        awaitTag(AddItemDialogTags.DIALOG)
        onNodeWithText("Delete").performClick()

        awaitText("Delete balance?")
        onNodeWithText("Lidl will be removed.").assertIsDisplayed()
        onNodeWithTag(DeleteBalanceDialogTags.CONFIRM_BUTTON).performClick()

        awaitText("Balance deleted")
        assertEquals(listOf("lidl"), balances.deletedIds)
    }

    @Test
    fun deletingOneBalance_canBeCancelled() = runComposeUiTest {
        balances.balances = listOf(lidl)
        show()
        awaitText("Lidl")

        onNodeWithText("Lidl").performClick()
        awaitTag(AddItemDialogTags.DIALOG)
        onNodeWithText("Delete").performClick()
        awaitTag(DeleteBalanceDialogTags.DIALOG)
        onNodeWithTag(DeleteBalanceDialogTags.CANCEL_BUTTON).performClick()

        waitForIdle()
        onNodeWithTag(DeleteBalanceDialogTags.DIALOG).assertDoesNotExist()
        assertEquals(emptyList(), balances.deletedIds)
    }

    @Test
    fun addButton_opensTheAddItemDialog() = runComposeUiTest {
        show()
        awaitTag(VaultHomeTags.ADD_ITEM_BUTTON)

        onNodeWithTag(VaultHomeTags.ADD_ITEM_BUTTON).performClick()

        awaitTag(AddItemDialogTags.DIALOG)
        onNodeWithTag(AddItemDialogTags.CANCEL_BUTTON).performClick()
        waitForIdle()
        onNodeWithTag(AddItemDialogTags.DIALOG).assertDoesNotExist()
    }

    @Test
    fun transferButton_opensTheTransferDialog() = runComposeUiTest {
        show()
        awaitTag(VaultHomeTags.TRANSFER_BUTTON)

        onNodeWithTag(VaultHomeTags.TRANSFER_BUTTON).performClick()

        awaitTag(TransferDialogTags.DIALOG)
        onNodeWithTag(TransferDialogTags.CANCEL_BUTTON).performClick()
        waitForIdle()
        onNodeWithTag(TransferDialogTags.DIALOG).assertDoesNotExist()
    }

    @Test
    fun drawer_showsTheUserAndOpensCards() = runComposeUiTest {
        show()
        awaitTag(VaultHomeTags.MENU_BUTTON)

        onNodeWithTag(VaultHomeTags.MENU_BUTTON).performClick()
        awaitText("Ada Lovelace")
        onNodeWithText("ada@example.com").assertIsDisplayed()
        onNodeWithTag(VaultHomeTags.DRAWER_CARDS_ITEM).performClick()

        waitUntil(timeoutMillis = 5_000) { addCardClicks == 1 }
    }

    @Test
    fun drawer_signOutLeavesTheVault() = runComposeUiTest {
        show()
        awaitTag(VaultHomeTags.MENU_BUTTON)

        onNodeWithTag(VaultHomeTags.MENU_BUTTON).performClick()
        awaitText("Sign Out")
        onAllNodesWithText("Sign Out").onFirst().performClick()

        waitUntil(timeoutMillis = 5_000) { signedOut == 1 }
        assertEquals(1, authClient.signOutCount)
    }

    @Test
    fun drawer_addsSampleBalancesInDebugBuilds() = runComposeUiTest {
        show(seeder = { Result.success(50) })
        awaitTag(VaultHomeTags.MENU_BUTTON)

        onNodeWithTag(VaultHomeTags.MENU_BUTTON).performClick()
        awaitText("Add 50 sample items (debug)")
        onNodeWithText("Add 50 sample items (debug)").performClick()

        awaitText("Added 50 sample items")
    }

    @Test
    fun drawer_sampleBalancesWithoutACard_saysToAddOne() = runComposeUiTest {
        show(seeder = { Result.failure(NoCardsForSamplesException()) })
        awaitTag(VaultHomeTags.MENU_BUTTON)

        onNodeWithTag(VaultHomeTags.MENU_BUTTON).performClick()
        awaitText("Add 50 sample items (debug)")
        onNodeWithText("Add 50 sample items (debug)").performClick()

        awaitText("No cards yet")
    }

    @Test
    fun withoutTheDebugModule_theSampleItemIsHidden() = runComposeUiTest {
        show()
        awaitTag(VaultHomeTags.MENU_BUTTON)

        onNodeWithText("Add 50 sample items (debug)").assertDoesNotExist()
    }
}
