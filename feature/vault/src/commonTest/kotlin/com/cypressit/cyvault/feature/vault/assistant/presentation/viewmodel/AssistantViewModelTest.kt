package com.cypressit.cyvault.feature.vault.assistant.presentation.viewmodel

import com.cypressit.cyvault.feature.vault.assistant.domain.model.AssistantQuestion
import com.cypressit.cyvault.feature.vault.assistant.domain.model.AssistantTurn
import com.cypressit.cyvault.feature.vault.assistant.domain.repository.AssistantBusyException
import com.cypressit.cyvault.feature.vault.assistant.domain.repository.AssistantTimeoutException
import com.cypressit.cyvault.feature.vault.assistant.domain.usecase.AskAssistantUseCase
import com.cypressit.cyvault.feature.vault.assistant.presentation.model.ChatMessageUi
import com.cypressit.cyvault.feature.vault.fake.FakeAssistantRepository
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.ExperimentalCoroutinesApi
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.test.StandardTestDispatcher
import kotlinx.coroutines.test.advanceUntilIdle
import kotlinx.coroutines.test.resetMain
import kotlinx.coroutines.test.runTest
import kotlinx.coroutines.test.setMain
import kotlin.test.AfterTest
import kotlin.test.BeforeTest
import kotlin.test.Test
import kotlin.test.assertEquals
import kotlin.test.assertFalse
import kotlin.test.assertTrue

@OptIn(ExperimentalCoroutinesApi::class) // setMain, resetMain, advanceUntilIdle
class AssistantViewModelTest {

    private val dispatcher = StandardTestDispatcher()
    private val repository = FakeAssistantRepository()

    @BeforeTest fun setUp() = Dispatchers.setMain(dispatcher)

    @AfterTest fun tearDown() = Dispatchers.resetMain()

    private fun viewModel() = AssistantViewModel(AskAssistantUseCase(repository))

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
}
