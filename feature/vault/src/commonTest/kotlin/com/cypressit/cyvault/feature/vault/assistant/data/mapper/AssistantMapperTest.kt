package com.cypressit.cyvault.feature.vault.assistant.data.mapper

import com.cypressit.cyvault.feature.vault.assistant.data.remote.dto.AssistantFeedbackRequestDto
import com.cypressit.cyvault.feature.vault.assistant.data.remote.dto.AssistantRequestDto
import com.cypressit.cyvault.feature.vault.assistant.data.remote.dto.AssistantResponseDto
import com.cypressit.cyvault.feature.vault.assistant.data.remote.dto.AssistantTurnDto
import com.cypressit.cyvault.feature.vault.assistant.data.remote.dto.AssistantUsageDto
import com.cypressit.cyvault.feature.vault.assistant.data.remote.dto.SharedChatDto
import com.cypressit.cyvault.feature.vault.assistant.domain.model.AnswerRating
import com.cypressit.cyvault.feature.vault.assistant.domain.model.AssistantAnswer
import com.cypressit.cyvault.feature.vault.assistant.domain.model.AssistantTurn
import com.cypressit.cyvault.feature.vault.assistant.domain.model.AssistantUsage
import com.cypressit.cyvault.feature.vault.assistant.domain.model.SharedChat
import kotlin.test.Test
import kotlin.test.assertEquals

class AssistantMapperTest {

    @Test
    fun response_becomesTheAnswerWithoutSurroundingSpace() {
        assertEquals(AssistantAnswer("12.50 EUR"), AssistantResponseDto(answer = "\n 12.50 EUR \n").toDomain())
    }

    @Test
    fun response_carriesItsUsage() {
        val dto = AssistantResponseDto(
            answer = "12.50 EUR",
            usage = AssistantUsageDto(3000, 1000, 120, 3120, 0.0022, "USD"),
        )

        assertEquals(
            AssistantAnswer("12.50 EUR", AssistantUsage(3000, 1000, 120, 3120, 0.0022, "USD")),
            dto.toDomain(),
        )
    }

    @Test
    fun question_becomesTheRequest() {
        assertEquals(AssistantRequestDto(question = "Fruit?"), "Fruit?".toAssistantRequestDto())
    }

    @Test
    fun question_carriesTheHistory() {
        assertEquals(
            AssistantRequestDto(
                question = "And October?",
                history = listOf(AssistantTurnDto(question = "September?", answer = "695.28 EUR")),
            ),
            "And October?".toAssistantRequestDto(listOf(AssistantTurn("September?", "695.28 EUR"))),
        )
    }

    @Test
    fun response_carriesTheAnswerId() {
        assertEquals("answer-1", AssistantResponseDto(answer = "12.50 EUR", answerId = "answer-1").toDomain().id)
    }

    @Test
    fun like_becomesUpWithoutAChat() {
        assertEquals(
            AssistantFeedbackRequestDto(answerId = "answer-1", rating = "up"),
            AnswerRating.Like.toFeedbackRequestDto("answer-1", sharedChat = null),
        )
    }

    @Test
    fun sharedDislike_becomesDownWithTheChat() {
        val chat = SharedChat(listOf(AssistantTurn("September?", "10 EUR.")), "October?", "12 EUR.")

        assertEquals(
            AssistantFeedbackRequestDto(
                answerId = "answer-2",
                rating = "down",
                sharedChat = SharedChatDto(
                    question = "October?",
                    answer = "12 EUR.",
                    history = listOf(AssistantTurnDto("September?", "10 EUR.")),
                ),
            ),
            AnswerRating.Dislike.toFeedbackRequestDto("answer-2", chat),
        )
    }
}
