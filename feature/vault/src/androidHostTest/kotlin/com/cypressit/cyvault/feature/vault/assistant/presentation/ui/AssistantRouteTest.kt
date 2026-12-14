package com.cypressit.cyvault.feature.vault.assistant.presentation.ui

import androidx.compose.ui.test.ComposeUiTest
import androidx.compose.ui.test.ExperimentalTestApi
import androidx.compose.ui.test.assertIsDisplayed
import androidx.compose.ui.test.onAllNodesWithText
import androidx.compose.ui.test.onNodeWithTag
import androidx.compose.ui.test.onNodeWithText
import androidx.compose.ui.test.performClick
import androidx.compose.ui.test.v2.runComposeUiTest
import com.cypressit.cyvault.feature.vault.assistant.domain.repository.AssistantBudgetExceededException
import com.cypressit.cyvault.feature.vault.assistant.domain.repository.AssistantBusyException
import com.cypressit.cyvault.feature.vault.assistant.domain.repository.AssistantRateLimitedException
import com.cypressit.cyvault.feature.vault.assistant.domain.repository.AssistantTimeoutException
import com.cypressit.cyvault.feature.vault.assistant.domain.usecase.AskAssistantUseCase
import com.cypressit.cyvault.feature.vault.assistant.domain.usecase.RateAnswerUseCase
import com.cypressit.cyvault.feature.vault.assistant.presentation.viewmodel.AssistantViewModel
import com.cypressit.cyvault.feature.vault.fake.FakeAssistantRepository
import com.cypressit.cyvault.systemdesign.theme.CyTheme
import com.cypressit.cyvault.testtags.AssistantTags
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import kotlin.time.Duration.Companion.hours
import kotlin.time.Duration.Companion.seconds

/** The route with a real ViewModel: taps go through onIntent, and failures show as a snackbar. */
@OptIn(ExperimentalTestApi::class) // runComposeUiTest
@RunWith(RobolectricTestRunner::class)
class AssistantRouteTest {

    private fun ComposeUiTest.showRoute(repository: FakeAssistantRepository) {
        // Built outside setContent: a ViewModel constructed in a composable is a lint error.
        val viewModel = AssistantViewModel(AskAssistantUseCase(repository), RateAnswerUseCase(repository))
        setContent {
            CyTheme(darkTheme = false) {
                AssistantRoute(onNavigateBack = {}, viewModel = viewModel)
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
    fun dislike_asksToShareAndRateFailureShowsASnackbar() = runComposeUiTest {
        showRoute(FakeAssistantRepository(rateError = IllegalStateException()))
        askFruit()
        awaitText("You spent 12.50 EUR on fruit.")

        onNodeWithTag(AssistantTags.DISLIKE_BUTTON).performClick()
        awaitText("Share this chat?")
        onNodeWithTag(AssistantTags.SHARE_DECLINE).performClick()

        awaitText("Couldn't save your feedback. Try again.")
    }
}
