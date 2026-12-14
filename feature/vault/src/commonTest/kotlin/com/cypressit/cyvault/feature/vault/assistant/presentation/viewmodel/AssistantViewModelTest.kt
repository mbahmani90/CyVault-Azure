package com.cypressit.cyvault.feature.vault.assistant.presentation.viewmodel

import com.cypressit.cyvault.feature.vault.assistant.domain.model.AnswerRating
import com.cypressit.cyvault.feature.vault.assistant.domain.model.AssistantQuestion
import com.cypressit.cyvault.feature.vault.assistant.domain.model.AssistantTurn
import com.cypressit.cyvault.feature.vault.assistant.domain.model.SharedChat
import com.cypressit.cyvault.feature.vault.assistant.domain.repository.AssistantBudgetExceededException
import com.cypressit.cyvault.feature.vault.assistant.domain.repository.AssistantBusyException
import com.cypressit.cyvault.feature.vault.assistant.domain.repository.AssistantDuplicateRequestException
import com.cypressit.cyvault.feature.vault.assistant.domain.repository.AssistantRateLimitedException
import com.cypressit.cyvault.feature.vault.assistant.domain.repository.AssistantTimeoutException
import com.cypressit.cyvault.feature.vault.assistant.domain.usecase.AskAssistantUseCase
import com.cypressit.cyvault.feature.vault.assistant.domain.usecase.LoadAssistantModelsUseCase
import com.cypressit.cyvault.feature.vault.assistant.domain.usecase.RateAnswerUseCase
import com.cypressit.cyvault.feature.vault.assistant.domain.usecase.SaveAssistantModelUseCase
import com.cypressit.cyvault.feature.vault.assistant.presentation.model.ChatMessageUi
import com.cypressit.cyvault.feature.vault.fake.FakeAssistantRepository
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.ExperimentalCoroutinesApi
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.test.StandardTestDispatcher
import kotlinx.coroutines.test.TestScope
import kotlinx.coroutines.test.advanceUntilIdle
import kotlinx.coroutines.test.resetMain
import kotlinx.coroutines.test.runTest
import kotlinx.coroutines.test.setMain
import kotlin.test.AfterTest
import kotlin.test.BeforeTest
import kotlin.test.Test
import kotlin.test.assertEquals
import kotlin.test.assertFalse
import kotlin.test.assertNull
import kotlin.test.assertTrue
import kotlin.time.Duration.Companion.hours
import kotlin.time.Duration.Companion.seconds

@OptIn(ExperimentalCoroutinesApi::class) // setMain, resetMain, advanceUntilIdle
class AssistantViewModelTest {

    private val dispatcher = StandardTestDispatcher()
    private val repository = FakeAssistantRepository()

    @BeforeTest fun setUp() = Dispatchers.setMain(dispatcher)

    @AfterTest fun tearDown() = Dispatchers.resetMain()

    private fun viewModel() = AssistantViewModel(
        AskAssistantUseCase(repository),
        RateAnswerUseCase(repository),
        LoadAssistantModelsUseCase(repository),
        SaveAssistantModelUseCase(repository),
    )

    private fun AssistantViewModel.send(question: String) {
        onIntent(AssistantIntent.QuestionChanged(question))
        onIntent(AssistantIntent.SendQuestion)
    }

    @Test
    fun startsEmptyWithSuggestions() {
        val state = viewModel().state.value

        assertTrue(state.messages.isEmpty())
        assertTrue(state.showsSuggestions)
        assertFalse(state.isSendEnabled)
    }

    @Test
    fun send_showsTheQuestionAndThenTheAnswer() = runTest(dispatcher) {
        repository.gate = CompletableDeferred()
        val viewModel = viewModel()

        viewModel.send("  Fruit this month?  ")
        dispatcher.scheduler.runCurrent()

        val asking = viewModel.state.value
        assertEquals(listOf("Fruit this month?"), asking.messages.map { it.text })
        assertEquals("", asking.question)
        assertTrue(asking.isAsking)
        assertFalse(asking.showsSuggestions)

        repository.gate!!.complete(Unit)
        advanceUntilIdle()

        val answered = viewModel.state.value
        assertEquals(
            listOf(ChatMessageUi.Author.User, ChatMessageUi.Author.Assistant),
            answered.messages.map { it.author },
        )
        assertEquals(repository.answer, answered.messages.last().text)
        assertFalse(answered.isAsking)
        assertEquals(listOf("Fruit this month?"), repository.questions)
    }

    @Test
    fun followUp_carriesTheEarlierTurns() = runTest(dispatcher) {
        val viewModel = viewModel()

        viewModel.send("How much did I spend in September?")
        advanceUntilIdle()
        viewModel.send("What about October?")
        advanceUntilIdle()

        assertEquals(
            listOf(emptyList(), listOf(AssistantTurn("How much did I spend in September?", repository.answer))),
            repository.histories,
        )
    }

    @Test
    fun failedQuestion_isNotInTheHistory() = runTest(dispatcher) {
        val viewModel = viewModel()
        repository.error = AssistantBusyException()
        viewModel.send("September?")
        advanceUntilIdle()

        repository.error = null
        viewModel.onIntent(AssistantIntent.SuggestionClicked("October?"))
        advanceUntilIdle()

        assertEquals(emptyList(), repository.histories.last())
    }

    @Test
    fun suggestion_isAskedAsItIs() = runTest(dispatcher) {
        val viewModel = viewModel()

        viewModel.onIntent(AssistantIntent.SuggestionClicked("What did my car cost me this year?"))
        advanceUntilIdle()

        assertEquals(listOf("What did my car cost me this year?"), repository.questions)
        assertEquals(2, viewModel.state.value.messages.size)
    }

    @Test
    fun blankQuestion_isNotSent() = runTest(dispatcher) {
        val viewModel = viewModel()

        viewModel.send("   ")
        advanceUntilIdle()

        assertTrue(repository.questions.isEmpty())
        assertTrue(viewModel.state.value.messages.isEmpty())
    }

    @Test
    fun secondQuestion_whileAsking_isNotSent() = runTest(dispatcher) {
        repository.gate = CompletableDeferred()
        val viewModel = viewModel()

        viewModel.send("Fruit?")
        dispatcher.scheduler.runCurrent()
        viewModel.send("Car?")

        assertFalse(viewModel.state.value.isSendEnabled)
        repository.gate!!.complete(Unit)
        advanceUntilIdle()
        assertEquals(listOf("Fruit?"), repository.questions)
        // The second question waits in the field.
        assertEquals("Car?", viewModel.state.value.question)
    }

    @Test
    fun question_isCappedAtTheApiLimit() {
        val viewModel = viewModel()

        viewModel.onIntent(AssistantIntent.QuestionChanged("a".repeat(AssistantQuestion.MAX_LENGTH + 5)))

        assertEquals(AssistantQuestion.MAX_LENGTH, viewModel.state.value.question.length)
    }

    @Test
    fun busy_putsTheQuestionBackAndReportsBusy() = runTest(dispatcher) {
        repository.error = AssistantBusyException()
        val viewModel = viewModel()

        viewModel.send("Fruit?")
        advanceUntilIdle()

        val state = viewModel.state.value
        assertTrue(state.messages.isEmpty())
        assertEquals("Fruit?", state.question)
        assertFalse(state.isAsking)
        assertEquals(AssistantEffect.AskFailed(AssistantError.Busy), viewModel.effect.first())
    }

    @Test
    fun timeout_reportsTimedOut() = runTest(dispatcher) {
        repository.error = AssistantTimeoutException()
        val viewModel = viewModel()

        viewModel.send("Fruit?")
        advanceUntilIdle()

        assertEquals(AssistantEffect.AskFailed(AssistantError.TimedOut), viewModel.effect.first())
    }

    @Test
    fun otherError_reportsFailed() = runTest(dispatcher) {
        repository.error = IllegalStateException("boom")
        val viewModel = viewModel()

        viewModel.send("Fruit?")
        advanceUntilIdle()

        assertEquals(AssistantEffect.AskFailed(AssistantError.Failed), viewModel.effect.first())
    }

    /** Fails the question with [error] and returns the reported reason, after checking the question is back. */
    private suspend fun TestScope.reasonFor(error: Throwable): AssistantError {
        repository.error = error
        val viewModel = viewModel()

        viewModel.send("Fruit?")
        advanceUntilIdle()

        val state = viewModel.state.value
        assertFalse(state.isAsking)
        assertEquals("Fruit?", state.question)
        assertTrue(state.messages.isEmpty())
        assertEquals(1, repository.questions.size, "not retried")
        return (viewModel.effect.first() as AssistantEffect.AskFailed).reason
    }

    @Test
    fun rateLimited_shortWait_reportsRateLimited() = runTest(dispatcher) {
        assertEquals(AssistantError.RateLimited, reasonFor(AssistantRateLimitedException(30.seconds)))
    }

    @Test
    fun rateLimited_aMinute_isStillRateLimited() = runTest(dispatcher) {
        assertEquals(AssistantError.RateLimited, reasonFor(AssistantRateLimitedException(60.seconds)))
    }

    @Test
    fun rateLimited_unknownWait_reportsRateLimited() = runTest(dispatcher) {
        assertEquals(AssistantError.RateLimited, reasonFor(AssistantRateLimitedException(retryAfter = null)))
    }

    @Test
    fun rateLimited_overAMinute_reportsTheDailyQuestionLimit() = runTest(dispatcher) {
        assertEquals(AssistantError.DailyQuestionLimit, reasonFor(AssistantRateLimitedException(5.hours)))
    }

    @Test
    fun budgetExceeded_reportsBudgetExceeded() = runTest(dispatcher) {
        assertEquals(AssistantError.BudgetExceeded, reasonFor(AssistantBudgetExceededException(3.hours)))
    }

    @Test
    fun budgetExceeded_unknownWait_reportsBudgetExceeded() = runTest(dispatcher) {
        assertEquals(AssistantError.BudgetExceeded, reasonFor(AssistantBudgetExceededException(retryAfter = null)))
    }

    @Test
    fun duplicateRequest_reportsFailed() = runTest(dispatcher) {
        assertEquals(AssistantError.Failed, reasonFor(AssistantDuplicateRequestException()))
    }

    @Test
    fun failure_keepsWhatTheUserTypedMeanwhile() = runTest(dispatcher) {
        repository.gate = CompletableDeferred()
        repository.error = AssistantBusyException()
        val viewModel = viewModel()

        viewModel.send("Fruit?")
        dispatcher.scheduler.runCurrent()
        viewModel.onIntent(AssistantIntent.QuestionChanged("Car?"))
        repository.gate!!.complete(Unit)
        advanceUntilIdle()

        assertEquals("Car?", viewModel.state.value.question)
    }

    private fun AssistantViewModel.answerId(index: Int = 0): Long =
        state.value.messages.filter { it.author == ChatMessageUi.Author.Assistant }[index].id

    private fun AssistantViewModel.ratingOf(messageId: Long): ChatMessageUi.RatingUi? =
        state.value.messages.single { it.id == messageId }.rating

    @Test
    fun answerWithAnId_canBeRated_andOneWithout_cannot() = runTest(dispatcher) {
        val viewModel = viewModel()
        viewModel.send("Fruit?")
        advanceUntilIdle()
        repository.answersHaveIds = false
        viewModel.send("Car?")
        advanceUntilIdle()

        val answers = viewModel.state.value.messages.filter { it.author == ChatMessageUi.Author.Assistant }
        assertEquals(listOf(true, false), answers.map { it.canRate })
        assertTrue(viewModel.state.value.messages.filter { it.author == ChatMessageUi.Author.User }.none { it.canRate })
    }

    @Test
    fun like_isShownAndSaved() = runTest(dispatcher) {
        val viewModel = viewModel()
        viewModel.send("Fruit?")
        advanceUntilIdle()

        viewModel.onIntent(AssistantIntent.LikeAnswer(viewModel.answerId()))
        advanceUntilIdle()

        assertEquals(ChatMessageUi.RatingUi.Liked, viewModel.ratingOf(viewModel.answerId()))
        assertEquals(listOf(FakeAssistantRepository.Rating("answer-1", AnswerRating.Like, null)), repository.ratings)
        assertFalse(viewModel.state.value.showsSharePrompt)
    }

    @Test
    fun secondLike_isNotSentAgain() = runTest(dispatcher) {
        val viewModel = viewModel()
        viewModel.send("Fruit?")
        advanceUntilIdle()

        viewModel.onIntent(AssistantIntent.LikeAnswer(viewModel.answerId()))
        viewModel.onIntent(AssistantIntent.LikeAnswer(viewModel.answerId()))
        advanceUntilIdle()

        assertEquals(1, repository.ratings.size)
    }

    @Test
    fun dislike_asksToShare_andSendsNothingYet() = runTest(dispatcher) {
        val viewModel = viewModel()
        viewModel.send("Fruit?")
        advanceUntilIdle()

        viewModel.onIntent(AssistantIntent.DislikeAnswer(viewModel.answerId()))
        advanceUntilIdle()

        assertEquals(viewModel.answerId(), viewModel.state.value.sharePromptFor)
        assertEquals(ChatMessageUi.RatingUi.Disliked, viewModel.ratingOf(viewModel.answerId()))
        assertTrue(repository.ratings.isEmpty())
    }

    @Test
    fun dislike_shared_sendsTheChatAsTheQuestionWasAsked() = runTest(dispatcher) {
        val viewModel = viewModel()
        viewModel.send("September?")
        advanceUntilIdle()
        viewModel.send("What about October?")
        advanceUntilIdle()

        viewModel.onIntent(AssistantIntent.DislikeAnswer(viewModel.answerId(index = 1)))
        viewModel.onIntent(AssistantIntent.ShareChatAnswered(share = true))
        advanceUntilIdle()

        assertNull(viewModel.state.value.sharePromptFor)
        assertEquals(
            listOf(
                FakeAssistantRepository.Rating(
                    "answer-2",
                    AnswerRating.Dislike,
                    SharedChat(
                        history = listOf(AssistantTurn("September?", repository.answer)),
                        question = "What about October?",
                        answer = repository.answer,
                    ),
                ),
            ),
            repository.ratings,
        )
    }

    @Test
    fun dislike_notShared_sendsOnlyTheDislike() = runTest(dispatcher) {
        val viewModel = viewModel()
        viewModel.send("Fruit?")
        advanceUntilIdle()

        viewModel.onIntent(AssistantIntent.DislikeAnswer(viewModel.answerId()))
        viewModel.onIntent(AssistantIntent.ShareChatAnswered(share = false))
        advanceUntilIdle()

        assertEquals(listOf(FakeAssistantRepository.Rating("answer-1", AnswerRating.Dislike, null)), repository.ratings)
        assertEquals(ChatMessageUi.RatingUi.Disliked, viewModel.ratingOf(viewModel.answerId()))
    }

    @Test
    fun failedRating_goesBackToThePreviousOne_andReportsIt() = runTest(dispatcher) {
        val viewModel = viewModel()
        viewModel.send("Fruit?")
        advanceUntilIdle()
        viewModel.onIntent(AssistantIntent.LikeAnswer(viewModel.answerId()))
        advanceUntilIdle()

        repository.rateError = IllegalStateException("offline")
        viewModel.onIntent(AssistantIntent.DislikeAnswer(viewModel.answerId()))
        viewModel.onIntent(AssistantIntent.ShareChatAnswered(share = false))
        advanceUntilIdle()

        assertEquals(ChatMessageUi.RatingUi.Liked, viewModel.ratingOf(viewModel.answerId()))
        assertEquals(AssistantEffect.RateFailed, viewModel.effect.first())
    }
}
