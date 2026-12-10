package com.cypressit.cyvault.feature.vault.assistant.presentation.ui

import androidx.compose.material3.SnackbarHostState
import androidx.compose.ui.test.ComposeUiTest
import androidx.compose.ui.test.ExperimentalTestApi
import androidx.compose.ui.test.assertIsDisplayed
import androidx.compose.ui.test.assertIsEnabled
import androidx.compose.ui.test.assertIsNotEnabled
import androidx.compose.ui.test.onAllNodesWithTag
import androidx.compose.ui.test.onNodeWithTag
import androidx.compose.ui.test.onNodeWithText
import androidx.compose.ui.test.performClick
import androidx.compose.ui.test.performImeAction
import androidx.compose.ui.test.performTextInput
import androidx.compose.ui.test.v2.runComposeUiTest
import com.cypressit.cyvault.feature.vault.assistant.presentation.model.ChatMessageUi
import com.cypressit.cyvault.feature.vault.assistant.presentation.viewmodel.AssistantIntent
import com.cypressit.cyvault.feature.vault.assistant.presentation.viewmodel.AssistantState
import com.cypressit.cyvault.systemdesign.theme.CyTheme
import com.cypressit.cyvault.testtags.AssistantTags
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import kotlin.test.assertEquals
import kotlin.test.assertTrue

/** The stateless assistant screen: what each state shows, and the intent each tap sends. */
@OptIn(ExperimentalTestApi::class) // runComposeUiTest
@RunWith(RobolectricTestRunner::class)
class AssistantScreenTest {

    private val intents = mutableListOf<AssistantIntent>()
    private var backClicks = 0

    private val question = ChatMessageUi(id = 0, author = ChatMessageUi.Author.User, text = "Fruit this month?")
    private val answer = ChatMessageUi(
        id = 1,
        author = ChatMessageUi.Author.Assistant,
        text = "You spent 12.50 EUR on fruit.",
        bold = listOf(10..18),
        usage = ChatMessageUi.UsageUi(tokens = "1,240", cost = "$0.0011"),
        canRate = true,
    )

    private fun ComposeUiTest.show(state: AssistantState) = setContent {
        CyTheme(darkTheme = false) {
            AssistantScreen(
                state = state,
                onIntent = { intents += it },
                snackbarHostState = SnackbarHostState(),
                onNavigateBack = { backClicks++ },
            )
        }
    }

    @Test
    fun emptyConversation_showsTheIntroAndSuggestions() = runComposeUiTest {
        show(AssistantState())

        onNodeWithText("Ask about your money").assertIsDisplayed()
        assertEquals(3, onAllNodesWithTag(AssistantTags.SUGGESTION).fetchSemanticsNodes().size)
    }

    @Test
    fun suggestion_sendsSuggestionClicked() = runComposeUiTest {
        show(AssistantState())

        onNodeWithText("How much did I spend on fruit this month?").performClick()

        assertEquals(
            listOf<AssistantIntent>(AssistantIntent.SuggestionClicked("How much did I spend on fruit this month?")),
            intents,
        )
    }

    @Test
    fun typing_sendsQuestionChanged() = runComposeUiTest {
        show(AssistantState())

        onNodeWithTag(AssistantTags.QUESTION_FIELD).performTextInput("car")

        assertEquals(listOf<AssistantIntent>(AssistantIntent.QuestionChanged("car")), intents)
    }

    @Test
    fun sendIsDisabledWithoutAQuestion() = runComposeUiTest {
        show(AssistantState())

        onNodeWithTag(AssistantTags.SEND_BUTTON).assertIsNotEnabled()
    }

    @Test
    fun send_sendsSendQuestion() = runComposeUiTest {
        show(AssistantState(question = "Car costs?"))

        onNodeWithTag(AssistantTags.SEND_BUTTON).assertIsEnabled().performClick()

        assertEquals(listOf<AssistantIntent>(AssistantIntent.SendQuestion), intents)
    }

    @Test
    fun keyboardSend_sendsSendQuestionOnlyWhenEnabled() = runComposeUiTest {
        show(AssistantState(question = "Car costs?"))

        onNodeWithTag(AssistantTags.QUESTION_FIELD).performImeAction()

        assertEquals(listOf<AssistantIntent>(AssistantIntent.SendQuestion), intents)
    }

    @Test
    fun keyboardSend_doesNothingWhileAsking() = runComposeUiTest {
        show(AssistantState(messages = listOf(question), question = "Again?", isAsking = true))

        onNodeWithTag(AssistantTags.QUESTION_FIELD).performImeAction()

        assertTrue(intents.isEmpty())
    }

    @Test
    fun conversation_showsTheQuestionAnswerAndUsage() = runComposeUiTest {
        show(AssistantState(messages = listOf(question, answer)))

        onNodeWithTag(AssistantTags.QUESTION_MESSAGE).assertIsDisplayed()
        onNodeWithText("You spent 12.50 EUR on fruit.").assertIsDisplayed()
        onNodeWithText("1,240 tokens · $0.0011").assertIsDisplayed()
    }

    @Test
    fun asking_showsTheThinkingBubble() = runComposeUiTest {
        show(AssistantState(messages = listOf(question), isAsking = true))

        onNodeWithTag(AssistantTags.THINKING).assertIsDisplayed()
        onNodeWithText("Thinking…").assertIsDisplayed()
    }

    @Test
    fun answerWithoutAnId_hasNoRatingButtons() = runComposeUiTest {
        show(AssistantState(messages = listOf(question, answer.copy(canRate = false, usage = null))))

        onNodeWithTag(AssistantTags.LIKE_BUTTON).assertDoesNotExist()
        onNodeWithTag(AssistantTags.ANSWER_USAGE).assertDoesNotExist()
    }

    @Test
    fun like_sendsLikeAnswer() = runComposeUiTest {
        show(AssistantState(messages = listOf(question, answer)))

        onNodeWithTag(AssistantTags.LIKE_BUTTON).performClick()

        assertEquals(listOf<AssistantIntent>(AssistantIntent.LikeAnswer(1)), intents)
    }

    @Test
    fun dislike_sendsDislikeAnswer() = runComposeUiTest {
        show(AssistantState(messages = listOf(question, answer.copy(rating = ChatMessageUi.RatingUi.Liked))))

        onNodeWithTag(AssistantTags.DISLIKE_BUTTON).performClick()

        assertEquals(listOf<AssistantIntent>(AssistantIntent.DislikeAnswer(1)), intents)
    }

    @Test
    fun disliked_showsTheSharePrompt() = runComposeUiTest {
        show(
            AssistantState(
                messages = listOf(question, answer.copy(rating = ChatMessageUi.RatingUi.Disliked)),
                sharePromptFor = 1,
            ),
        )

        onNodeWithText("Share this chat?").assertIsDisplayed()
    }

    @Test
    fun sharePrompt_shareSendsYes() = runComposeUiTest {
        show(AssistantState(messages = listOf(question, answer), sharePromptFor = 1))

        onNodeWithTag(AssistantTags.SHARE_CONFIRM).performClick()

        assertEquals(listOf<AssistantIntent>(AssistantIntent.ShareChatAnswered(true)), intents)
    }

    @Test
    fun sharePrompt_dontShareSendsNo() = runComposeUiTest {
        show(AssistantState(messages = listOf(question, answer), sharePromptFor = 1))

        onNodeWithTag(AssistantTags.SHARE_DECLINE).performClick()

        assertEquals(listOf<AssistantIntent>(AssistantIntent.ShareChatAnswered(false)), intents)
    }
}
