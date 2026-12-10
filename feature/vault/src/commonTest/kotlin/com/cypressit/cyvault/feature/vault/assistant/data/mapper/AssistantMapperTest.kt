package com.cypressit.cyvault.feature.vault.assistant.data.mapper

import com.cypressit.cyvault.feature.vault.assistant.data.remote.dto.AssistantRequestDto
import com.cypressit.cyvault.feature.vault.assistant.data.remote.dto.AssistantResponseDto
import com.cypressit.cyvault.feature.vault.assistant.data.remote.dto.AssistantTurnDto
import com.cypressit.cyvault.feature.vault.assistant.data.remote.dto.AssistantUsageDto
import com.cypressit.cyvault.feature.vault.assistant.domain.model.AssistantAnswer
import com.cypressit.cyvault.feature.vault.assistant.domain.model.AssistantTurn
import com.cypressit.cyvault.feature.vault.assistant.domain.model.AssistantUsage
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
}
