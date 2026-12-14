package com.cypressit.cyvault.feature.vault.assistant.presentation.ui

import androidx.compose.ui.test.ComposeUiTest
import androidx.compose.ui.test.ExperimentalTestApi
import androidx.compose.ui.test.assertCountEquals
import androidx.compose.ui.test.assertIsDisplayed
import androidx.compose.ui.test.assertTextEquals
import androidx.compose.ui.test.onAllNodesWithTag
import androidx.compose.ui.test.onAllNodesWithText
import androidx.compose.ui.test.onNodeWithTag
import androidx.compose.ui.test.onNodeWithText
import androidx.compose.ui.test.performClick
import androidx.compose.ui.test.v2.runComposeUiTest
import com.cypressit.cyvault.feature.vault.assistant.domain.repository.AssistantBudgetExceededException
import com.cypressit.cyvault.feature.vault.assistant.domain.repository.AssistantBusyException
import com.cypressit.cyvault.feature.vault.assistant.domain.repository.AssistantRateLimitedException
import com.cypressit.cyvault.feature.vault.assistant.domain.repository.AssistantTimeoutException
import com.cypressit.cyvault.feature.vault.assistant.domain.repository.AssistantUnknownModelException
import com.cypressit.cyvault.feature.vault.assistant.domain.usecase.AskAssistantUseCase
import com.cypressit.cyvault.feature.vault.assistant.domain.usecase.LoadAssistantModelsUseCase
import com.cypressit.cyvault.feature.vault.assistant.domain.usecase.RateAnswerUseCase
import com.cypressit.cyvault.feature.vault.assistant.domain.usecase.SaveAssistantModelUseCase
import com.cypressit.cyvault.feature.vault.assistant.presentation.viewmodel.AssistantViewModel
import com.cypressit.cyvault.feature.vault.fake.FakeAssistantRepository
import com.cypressit.cyvault.systemdesign.theme.CyTheme
import com.cypressit.cyvault.testtags.AssistantTags
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import kotlin.test.assertEquals
import kotlin.test.assertNull
import kotlin.time.Duration.Companion.hours
import kotlin.time.Duration.Companion.seconds

/** The route with a real ViewModel: taps go through onIntent, and failures show as a snackbar. */
@OptIn(ExperimentalTestApi::class) // runComposeUiTest
@RunWith(RobolectricTestRunner::class)
class AssistantRouteTest {

    private var termsOpened = 0

    private fun ComposeUiTest.showRoute(repository: FakeAssistantRepository) {
        // Built outside setContent: a ViewModel constructed in a composable is a lint error.
        val viewModel = AssistantViewModel(
            AskAssistantUseCase(repository),
            RateAnswerUseCase(repository),
            LoadAssistantModelsUseCase(repository),
            SaveAssistantModelUseCase(repository),
        )
        setContent {
            CyTheme(darkTheme = false) {
                AssistantRoute(onNavigateBack = {}, onOpenTerms = { termsOpened++ }, viewModel = viewModel)
            }
        }
    }

    private fun ComposeUiTest.awaitText(text: String) {
        waitUntil(timeoutMillis = 5_000) { onAllNodesWithText(text).fetchSemanticsNodes().isNotEmpty() }
        onNodeWithText(text).assertIsDisplayed()
    }

    private fun ComposeUiTest.askFruit() =
        onNodeWithText("How much did I spend on fruit this month?").performClick()

    @Test
    fun suggestion_isAskedAndAnswered() = runComposeUiTest {
        showRoute(FakeAssistantRepository())

        askFruit()

        awaitText("You spent 12.50 EUR on fruit.")
    }

    @Test
    fun busy_showsItsSnackbar() = runComposeUiTest {
        showRoute(FakeAssistantRepository(error = AssistantBusyException()))

        askFruit()

        awaitText("The assistant can't answer right now. Try again shortly.")
    }

    @Test
    fun timeout_showsItsSnackbar() = runComposeUiTest {
        showRoute(FakeAssistantRepository(error = AssistantTimeoutException()))

        askFruit()

        awaitText("The assistant took too long. Try again.")
    }

    @Test
    fun failure_showsItsSnackbar() = runComposeUiTest {
        showRoute(FakeAssistantRepository(error = IllegalStateException()))

        askFruit()

        awaitText("Couldn't get an answer. Try again.")
    }

    @Test
    fun rateLimited_showsItsSnackbar() = runComposeUiTest {
        showRoute(FakeAssistantRepository(error = AssistantRateLimitedException(30.seconds)))

        askFruit()

        awaitText("You're asking a bit fast. Try again in a minute.")
    }

    @Test
    fun dailyQuestionLimit_showsItsSnackbar() = runComposeUiTest {
        showRoute(FakeAssistantRepository(error = AssistantRateLimitedException(5.hours)))

        askFruit()

        awaitText("You've reached today's question limit. Try again tomorrow.")
    }

    @Test
    fun budgetExceeded_showsItsSnackbar() = runComposeUiTest {
        showRoute(FakeAssistantRepository(error = AssistantBudgetExceededException(5.hours)))

        askFruit()

        awaitText("You've reached today's assistant limit. It resets at midnight UTC.")
    }

    @Test
    fun unknownModel_showsItsSnackbarAndClearsTheChoice() = runComposeUiTest {
        val repository = FakeAssistantRepository(error = AssistantUnknownModelException(), savedModel = "gpt-retired")
        showRoute(repository)

        askFruit()

        awaitText("That model isn't available. Using the default.")
        assertNull(repository.savedModel)
    }

    @Test
    fun settingsIcon_opensTheDialog_andTheDropdownShowsTheLabels() = runComposeUiTest {
        showRoute(FakeAssistantRepository())

        onNodeWithTag(AssistantTags.SETTINGS_BUTTON).performClick()
        awaitText("Assistant model")
        waitUntil(timeoutMillis = 5_000) {
            onAllNodesWithTag(AssistantTags.MODEL_FIELD).fetchSemanticsNodes().isNotEmpty()
        }
        onNodeWithTag(AssistantTags.MODEL_FIELD).performClick()

        awaitText("GPT-5.4")
        // The field shows the default; the menu lists every model by label.
        val options = onAllNodesWithTag(AssistantTags.MODEL_OPTION)
        options.assertCountEquals(2)
        options[0].assertTextEquals("GPT-5.4 mini")
        options[1].assertTextEquals("GPT-5.4")
    }

    @Test
    fun pickingAModel_sendsItWithTheNextQuestion() = runComposeUiTest {
        val repository = FakeAssistantRepository()
        showRoute(repository)

        onNodeWithTag(AssistantTags.SETTINGS_BUTTON).performClick()
        waitUntil(timeoutMillis = 5_000) {
            onAllNodesWithTag(AssistantTags.MODEL_FIELD).fetchSemanticsNodes().isNotEmpty()
        }
        onNodeWithTag(AssistantTags.MODEL_FIELD).performClick()
        awaitText("GPT-5.4")
        onNodeWithText("GPT-5.4").performClick()
        onNodeWithTag(AssistantTags.MODEL_CONFIRM).performClick()
        waitForIdle()
        askFruit()

        awaitText("You spent 12.50 EUR on fruit.")
        assertEquals("gpt-5.4", repository.savedModel)
        assertEquals(listOf<String?>("gpt-5.4"), repository.sentModels)
    }

    @Test
    fun dislike_asksToShareAndRateFailureShowsASnackbar() = runComposeUiTest {
        showRoute(FakeAssistantRepository(rateError = IllegalStateException()))
        askFruit()
        awaitText("You spent 12.50 EUR on fruit.")

        onNodeWithTag(AssistantTags.DISLIKE_BUTTON).performClick()
        awaitText("Share this chat?")
        onNodeWithTag(AssistantTags.SHARE_DECLINE).performClick()

        awaitText("Couldn't save your feedback. Try again.")
    }

    @Test
    fun settingsTerms_closesTheDialogAndOpensTheTerms() = runComposeUiTest {
        showRoute(FakeAssistantRepository())

        onNodeWithTag(AssistantTags.SETTINGS_BUTTON).performClick()
        onNodeWithTag(AssistantTags.TERMS_BUTTON).performClick()
        waitForIdle()

        assertEquals(1, termsOpened)
        onNodeWithTag(AssistantTags.MODEL_DIALOG).assertDoesNotExist()
    }
}
