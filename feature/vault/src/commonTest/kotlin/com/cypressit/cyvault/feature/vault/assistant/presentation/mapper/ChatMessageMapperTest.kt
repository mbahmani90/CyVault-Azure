package com.cypressit.cyvault.feature.vault.assistant.presentation.mapper

import com.cypressit.cyvault.feature.vault.assistant.domain.model.AssistantAnswer
import com.cypressit.cyvault.feature.vault.assistant.presentation.model.ChatMessageUi
import kotlin.test.Test
import kotlin.test.assertEquals

class ChatMessageMapperTest {

    @Test
    fun answer_becomesAnAssistantBubble() {
        assertEquals(
            ChatMessageUi(id = 3, author = ChatMessageUi.Author.Assistant, text = "12.50 EUR"),
            AssistantAnswer("12.50 EUR").toChatMessage(id = 3),
        )
    }

    @Test
    fun question_becomesAUserBubble() {
        assertEquals(
            ChatMessageUi(id = 2, author = ChatMessageUi.Author.User, text = "Fruit?"),
            "Fruit?".toQuestionMessage(id = 2),
        )
    }
}
