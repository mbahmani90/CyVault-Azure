package com.cypressit.cyvault.feature.vault.assistant.domain.usecase

import com.cypressit.cyvault.feature.vault.assistant.domain.model.AnswerRating
import com.cypressit.cyvault.feature.vault.assistant.domain.model.AssistantQuestion
import com.cypressit.cyvault.feature.vault.assistant.domain.model.AssistantTurn
import com.cypressit.cyvault.feature.vault.assistant.domain.model.SharedChat
import com.cypressit.cyvault.feature.vault.fake.FakeAssistantRepository
import kotlinx.coroutines.test.runTest
import kotlin.test.Test
import kotlin.test.assertEquals
import kotlin.test.assertNull
import kotlin.test.assertTrue

class RateAnswerUseCaseTest {

    private val repository = FakeAssistantRepository()
    private val rateAnswer = RateAnswerUseCase(repository)

    @Test
    fun like_isSentWithoutAChat() = runTest {
        rateAnswer("answer-1", AnswerRating.Like, SharedChat(emptyList(), "Q", "A"))

        assertEquals(FakeAssistantRepository.Rating("answer-1", AnswerRating.Like, null), repository.ratings.single())
    }

    @Test
    fun sharedChat_isCutAsTheQuestionWasSent() = runTest {
        val history = (1..10).map { AssistantTurn("Q$it", "A".repeat(AssistantQuestion.MAX_ANSWER_LENGTH + 1)) }

        rateAnswer(
            "answer-1",
            AnswerRating.Dislike,
            SharedChat(
                history,
                "Q11",
                "B".repeat(
                    AssistantQuestion.MAX_ANSWER_LENGTH + 1,
                ),
            ),
        )

        val chat = repository.ratings.single().sharedChat!!
        assertEquals((5..10).map { "Q$it" }, chat.history.map { it.question })
        assertTrue(chat.history.all { it.answer.length == AssistantQuestion.MAX_ANSWER_LENGTH })
        assertEquals(AssistantQuestion.MAX_ANSWER_LENGTH, chat.answer.length)
    }

    @Test
    fun dislike_withoutAChat_sendsNone() = runTest {
        rateAnswer("answer-1", AnswerRating.Dislike)

        assertNull(repository.ratings.single().sharedChat)
    }
}
