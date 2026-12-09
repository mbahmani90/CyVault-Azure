package com.cypressit.cyvault.feature.vault.assistant.data.mapper

import com.cypressit.cyvault.feature.vault.assistant.data.remote.dto.AssistantRequestDto
import com.cypressit.cyvault.feature.vault.assistant.data.remote.dto.AssistantResponseDto
import com.cypressit.cyvault.feature.vault.assistant.domain.model.AssistantAnswer
import kotlin.test.Test
import kotlin.test.assertEquals

class AssistantMapperTest {

    @Test
    fun response_becomesTheAnswerWithoutSurroundingSpace() {
        assertEquals(AssistantAnswer("12.50 EUR"), AssistantResponseDto(answer = "\n 12.50 EUR \n").toDomain())
    }

    @Test
    fun question_becomesTheRequest() {
        assertEquals(AssistantRequestDto(question = "Fruit?"), "Fruit?".toAssistantRequestDto())
    }
}
