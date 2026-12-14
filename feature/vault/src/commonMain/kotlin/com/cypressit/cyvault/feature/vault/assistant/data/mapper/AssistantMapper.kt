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
import kotlin.time.Duration
import kotlin.time.Duration.Companion.seconds
import kotlin.uuid.ExperimentalUuidApi
import kotlin.uuid.Uuid

fun AssistantResponseDto.toDomain(): AssistantAnswer =
    AssistantAnswer(text = answer.trim(), usage = usage?.toDomain(), id = answerId)

fun AssistantUsageDto.toDomain(): AssistantUsage = AssistantUsage(
    inputTokens = inputTokens,
    cachedInputTokens = cachedInputTokens,
    outputTokens = outputTokens,
    totalTokens = totalTokens,
    cost = cost,
    currency = currency,
)

/**
 * The request for this question. [requestId] is new for every request built, so each question (and each
 * retry after a failure) gets its own id. A null [model] leaves it out: the API uses its default.
 */
fun String.toAssistantRequestDto(
    history: List<AssistantTurn> = emptyList(),
    model: String? = null,
    requestId: String = newRequestId(),
): AssistantRequestDto = AssistantRequestDto(
    question = this,
    history = history.map { it.toDto() },
    requestId = requestId,
    model = model,
)

/** The models, in the API's order, with the default selected. */
fun AssistantModelsResponseDto.toDomain(): AssistantModels =
    AssistantModels(defaultId = default, models = models.map { it.toDomain() })

fun AssistantModelDto.toDomain(): AssistantModel = AssistantModel(id = id, label = label)

/** A random GUID, e.g. "0f8fad5b-d9cb-469f-a165-70867728950e". */
@OptIn(ExperimentalUuidApi::class)
fun newRequestId(): String = Uuid.random().toString()

/**
 * The domain error for a 429: [AssistantBudgetExceededException] for "budget_exceeded", otherwise
 * (including a missing or unknown body) [AssistantRateLimitedException]. [retryAfterHeader] is the
 * `Retry-After` header.
 */
fun AssistantErrorDto?.toTooManyRequestsException(retryAfterHeader: String?): Exception {
    val retryAfter = retryAfterHeader.toRetryAfter()
    return when (this?.error) {
        ERROR_BUDGET_EXCEEDED -> AssistantBudgetExceededException(retryAfter)
        else -> AssistantRateLimitedException(retryAfter)
    }
}

/** A `Retry-After` in whole seconds; null when missing, negative or not a number (e.g. an HTTP date). */
fun String?.toRetryAfter(): Duration? = this?.trim()?.toLongOrNull()?.takeIf { it >= 0 }?.seconds

private const val ERROR_BUDGET_EXCEEDED = "budget_exceeded"

fun AssistantTurn.toDto(): AssistantTurnDto = AssistantTurnDto(question = question, answer = answer)

fun AnswerRating.toDto(): String = when (this) {
    AnswerRating.Like -> "up"
    AnswerRating.Dislike -> "down"
}

fun SharedChat.toDto(): SharedChatDto =
    SharedChatDto(question = question, answer = answer, history = history.map { it.toDto() })

fun AnswerRating.toFeedbackRequestDto(answerId: String, sharedChat: SharedChat?): AssistantFeedbackRequestDto =
    AssistantFeedbackRequestDto(answerId = answerId, rating = toDto(), sharedChat = sharedChat?.toDto())
