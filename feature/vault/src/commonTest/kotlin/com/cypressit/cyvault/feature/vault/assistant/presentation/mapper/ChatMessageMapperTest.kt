package com.cypressit.cyvault.feature.vault.assistant.presentation.mapper

import com.cypressit.cyvault.feature.vault.assistant.domain.model.AnswerRating
import com.cypressit.cyvault.feature.vault.assistant.domain.model.AssistantAnswer
import com.cypressit.cyvault.feature.vault.assistant.domain.model.AssistantUsage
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
    fun answerMarkdown_becomesPlainTextWithBoldParts() {
        val message = AssistantAnswer("On **2026-10-30**").toChatMessage(id = 4)

        assertEquals("On 2026-10-30", message.text)
        assertEquals(listOf(3..12), message.bold)
    }

    @Test
    fun usage_showsGroupedTokensAndTheCostToFourDecimals() {
        val answer = AssistantAnswer("12.50 EUR", AssistantUsage(1200, 0, 40, 1240, 0.00109, "USD"))

        assertEquals(ChatMessageUi.UsageUi(tokens = "1,240", cost = "$0.0011"), answer.toChatMessage(id = 3).usage)
    }

    @Test
    fun question_becomesAUserBubble() {
        assertEquals(
            ChatMessageUi(id = 2, author = ChatMessageUi.Author.User, text = "Fruit?"),
            "Fruit?".toQuestionMessage(id = 2),
        )
    }

    @Test
    fun answerWithAnId_canBeRated() {
        assertEquals(true, AssistantAnswer("12.50 EUR", id = "answer-1").toChatMessage(id = 3).canRate)
        assertEquals(false, AssistantAnswer("12.50 EUR").toChatMessage(id = 3).canRate)
    }

    @Test
    fun ratings_becomeTheirUiState() {
        assertEquals(ChatMessageUi.RatingUi.Liked, AnswerRating.Like.toRatingUi())
        assertEquals(ChatMessageUi.RatingUi.Disliked, AnswerRating.Dislike.toRatingUi())
    }
}
