package com.cypressit.cyvault.feature.vault.assistant.domain.usecase

import com.cypressit.cyvault.feature.vault.assistant.domain.model.AssistantQuestion
import com.cypressit.cyvault.feature.vault.assistant.domain.model.AssistantTurn
import com.cypressit.cyvault.feature.vault.assistant.domain.repository.AssistantBusyException
import com.cypressit.cyvault.feature.vault.assistant.domain.repository.AssistantUnknownModelException
import com.cypressit.cyvault.feature.vault.fake.FakeAssistantRepository
import kotlinx.coroutines.test.runTest
import kotlin.test.Test
import kotlin.test.assertEquals
import kotlin.test.assertIs
import kotlin.test.assertNull
import kotlin.test.assertTrue

class AskAssistantUseCaseTest {

    private val repository = FakeAssistantRepository()
    private val askAssistant = AskAssistantUseCase(repository)

    @Test
    fun sendsTheTrimmedQuestion() = runTest {
        val result = askAssistant("  Fruit this month?  ")

        assertEquals(listOf("Fruit this month?"), repository.questions)
        assertEquals(repository.answer, result.getOrNull()?.text)
    }

    @Test
    fun noSavedChoice_sendsNoModel() = runTest {
        askAssistant("Fruit?")

        assertEquals(listOf<String?>(null), repository.sentModels)
    }

    @Test
    fun savedChoice_isSent() = runTest {
        repository.savedModel = "gpt-5.4"

        askAssistant("Fruit?")

        assertEquals(listOf<String?>("gpt-5.4"), repository.sentModels)
    }

    @Test
    fun unknownModel_clearsTheChoiceAndFails() = runTest {
        repository.savedModel = "gpt-retired"
        repository.error = AssistantUnknownModelException()

        assertIs<AssistantUnknownModelException>(askAssistant("Fruit?").exceptionOrNull())
        assertNull(repository.savedModel)
    }

    @Test
    fun otherFailure_keepsTheChoice() = runTest {
        repository.savedModel = "gpt-5.4"
        repository.error = AssistantBusyException()

        askAssistant("Fruit?")

        assertEquals("gpt-5.4", repository.savedModel)
    }

    @Test
    fun sendsOnlyTheLastTurnsOfTheHistory() = runTest {
        val history = (1..10).map { AssistantTurn("Q$it", "A$it") }

        askAssistant("And October?", history)

        assertEquals(history.takeLast(AssistantQuestion.MAX_HISTORY_TURNS), repository.histories.single())
    }

    @Test
    fun cutsLongAnswersInTheHistory() = runTest {
        askAssistant("And October?", listOf(AssistantTurn("Q", "a".repeat(AssistantQuestion.MAX_ANSWER_LENGTH + 5))))

        assertEquals(AssistantQuestion.MAX_ANSWER_LENGTH, repository.histories.single().single().answer.length)
    }

    @Test
    fun blankQuestion_failsWithoutCallingTheApi() = runTest {
        assertTrue(askAssistant("   ").isFailure)
        assertTrue(repository.questions.isEmpty())
    }

    @Test
    fun tooLongQuestion_failsWithoutCallingTheApi() = runTest {
        assertTrue(askAssistant("a".repeat(AssistantQuestion.MAX_LENGTH + 1)).isFailure)
        assertTrue(repository.questions.isEmpty())
    }
}
