package com.cypressit.cyvault.feature.vault.assistant.data.mapper

import com.cypressit.cyvault.feature.vault.assistant.data.remote.dto.AssistantErrorDto
import com.cypressit.cyvault.feature.vault.assistant.data.remote.dto.AssistantFeedbackRequestDto
import com.cypressit.cyvault.feature.vault.assistant.data.remote.dto.AssistantModelDto
import com.cypressit.cyvault.feature.vault.assistant.data.remote.dto.AssistantModelsResponseDto
import com.cypressit.cyvault.feature.vault.assistant.data.remote.dto.AssistantRequestDto
import com.cypressit.cyvault.feature.vault.assistant.data.remote.dto.AssistantResponseDto
import com.cypressit.cyvault.feature.vault.assistant.data.remote.dto.AssistantTurnDto
import com.cypressit.cyvault.feature.vault.assistant.data.remote.dto.AssistantUsageDto
import com.cypressit.cyvault.feature.vault.assistant.data.remote.dto.SharedChatDto
import com.cypressit.cyvault.feature.vault.assistant.domain.model.AnswerRating
import com.cypressit.cyvault.feature.vault.assistant.domain.model.AssistantAnswer
import com.cypressit.cyvault.feature.vault.assistant.domain.model.AssistantModel
import com.cypressit.cyvault.feature.vault.assistant.domain.model.AssistantModels
import com.cypressit.cyvault.feature.vault.assistant.domain.model.AssistantTurn
import com.cypressit.cyvault.feature.vault.assistant.domain.model.AssistantUsage
import com.cypressit.cyvault.feature.vault.assistant.domain.model.SharedChat
import com.cypressit.cyvault.feature.vault.assistant.domain.repository.AssistantBudgetExceededException
import com.cypressit.cyvault.feature.vault.assistant.domain.repository.AssistantRateLimitedException
import kotlinx.serialization.json.Json
import kotlinx.serialization.json.jsonObject
import kotlinx.serialization.json.jsonPrimitive
import kotlin.test.Test
import kotlin.test.assertEquals
import kotlin.test.assertIs
import kotlin.test.assertNotEquals
import kotlin.test.assertNull
import kotlin.test.assertTrue
import kotlin.time.Duration.Companion.seconds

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
        assertEquals(
            AssistantRequestDto(question = "Fruit?", requestId = "id-1"),
            "Fruit?".toAssistantRequestDto(requestId = "id-1"),
        )
    }

    @Test
    fun question_carriesTheHistory() {
        assertEquals(
            AssistantRequestDto(
                question = "And October?",
                history = listOf(AssistantTurnDto(question = "September?", answer = "695.28 EUR")),
                requestId = "id-1",
            ),
            "And October?".toAssistantRequestDto(listOf(AssistantTurn("September?", "695.28 EUR")), requestId = "id-1"),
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

    @Test
    fun eachRequest_getsItsOwnGuid() {
        val first = "Fruit?".toAssistantRequestDto().requestId!!
        val second = "Fruit?".toAssistantRequestDto().requestId!!

        assertTrue(GUID.matches(first), first)
        assertTrue(GUID.matches(second), second)
        assertNotEquals(first, second)
    }

    @Test
    fun tooManyRequests_rateLimited_carriesRetryAfter() {
        val error = AssistantErrorDto("rate_limited", "Slow down.").toTooManyRequestsException("42")

        assertIs<AssistantRateLimitedException>(error)
        assertEquals(42.seconds, error.retryAfter)
    }

    @Test
    fun tooManyRequests_budgetExceeded_carriesRetryAfter() {
        val error = AssistantErrorDto("budget_exceeded", "Used up.").toTooManyRequestsException("3600")

        assertIs<AssistantBudgetExceededException>(error)
        assertEquals(3600.seconds, error.retryAfter)
    }

    @Test
    fun tooManyRequests_unknownOrMissingBody_isRateLimited() {
        assertIs<AssistantRateLimitedException>(AssistantErrorDto("something_new").toTooManyRequestsException("5"))
        assertIs<AssistantRateLimitedException>(null.toTooManyRequestsException(null))
    }

    @Test
    fun retryAfter_parsesWholeSeconds() {
        assertEquals(60.seconds, "60".toRetryAfter())
        assertEquals(0.seconds, " 0 ".toRetryAfter())
    }

    @Test
    fun retryAfter_missingOrInvalid_isNull() {
        assertNull(null.toRetryAfter())
        assertNull("".toRetryAfter())
        assertNull("soon".toRetryAfter())
        assertNull("-5".toRetryAfter())
        assertNull("1.5".toRetryAfter())
        assertNull("Wed, 21 Oct 2026 07:28:00 GMT".toRetryAfter())
    }

    @Test
    fun models_becomeTheDomainModelsInOrderWithTheDefaultSelected() {
        val dto = AssistantModelsResponseDto(
            default = "gpt-5.4-mini",
            models = listOf(AssistantModelDto("gpt-5.4-mini", "GPT-5.4 mini"), AssistantModelDto("gpt-5.4", "GPT-5.4")),
        )

        assertEquals(
            AssistantModels(
                defaultId = "gpt-5.4-mini",
                models = listOf(AssistantModel("gpt-5.4-mini", "GPT-5.4 mini"), AssistantModel("gpt-5.4", "GPT-5.4")),
                selectedId = "gpt-5.4-mini",
            ),
            dto.toDomain(),
        )
    }

    @Test
    fun modelsJson_isRead() {
        val dto = encodeDefaultsJson.decodeFromString<AssistantModelsResponseDto>(
            """{"default":"gpt-5.4-mini","models":[{"id":"gpt-5.4-mini","label":"GPT-5.4 mini"}]}""",
        )

        assertEquals(
            AssistantModels("gpt-5.4-mini", listOf(AssistantModel("gpt-5.4-mini", "GPT-5.4 mini"))),
            dto.toDomain(),
        )
    }

    @Test
    fun question_withAModel_carriesIt() {
        val request = "Fruit?".toAssistantRequestDto(model = "gpt-5.4", requestId = "id-1")

        assertEquals(AssistantRequestDto(question = "Fruit?", requestId = "id-1", model = "gpt-5.4"), request)
        val body = encodeDefaultsJson.encodeToString(AssistantRequestDto.serializer(), request)
        assertEquals("gpt-5.4", Json.parseToJsonElement(body).jsonObject.getValue("model").jsonPrimitive.content)
    }

    @Test
    fun question_withoutAModel_leavesItOutEvenWhenDefaultsAreEncoded() {
        val request = "Fruit?".toAssistantRequestDto(requestId = "id-1")

        assertNull(request.model)
        val body = encodeDefaultsJson.encodeToString(AssistantRequestDto.serializer(), request)
        assertTrue("model" !in Json.parseToJsonElement(body).jsonObject, body)
    }

    private companion object {
        val GUID = Regex("^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$")

        /** As the app's HttpClient encodes: with defaults. */
        val encodeDefaultsJson = Json { encodeDefaults = true }
    }
}
