package com.cypressit.cyvault.feature.vault.assistant.domain.repository

import com.cypressit.cyvault.feature.vault.assistant.domain.model.AnswerRating
import com.cypressit.cyvault.feature.vault.assistant.domain.model.AssistantAnswer
import com.cypressit.cyvault.feature.vault.assistant.domain.model.AssistantModels
import com.cypressit.cyvault.feature.vault.assistant.domain.model.AssistantTurn
import com.cypressit.cyvault.feature.vault.assistant.domain.model.SharedChat
import kotlin.time.Duration

/** Questions to the AI assistant about the user's own money. */
interface AssistantRepository {
    /**
     * The assistant's answer to [question], read after the earlier turns in [history]. Fails with [AssistantBusyException] or
     * [AssistantTimeoutException] when it can't answer now; asking again later may work. Fails with
     * [AssistantRateLimitedException] or [AssistantBudgetExceededException] when the user's limits are reached,
     * and with [AssistantDuplicateRequestException] when the API already got this request. [model] is a model id
     * from [models], or null for the API's default; one the API doesn't know fails with
     * [AssistantUnknownModelException].
     */
    suspend fun ask(question: String, history: List<AssistantTurn>, model: String? = null): Result<AssistantAnswer>

    /** The chat models the user may pick, with the API's default selected. */
    suspend fun models(): Result<AssistantModels>

    /** The model id the user saved, or null for the default. Kept across app restarts. */
    suspend fun savedModelId(): String?

    /** Saves the user's model choice; null clears it, so questions go to the default. */
    suspend fun saveModelId(modelId: String?): Result<Unit>

    /**
     * Saves the user's [rating] of the answer [answerId]; a later rating replaces it. With a dislike,
     * [sharedChat] is the chat the user agreed to share, or null.
     */
    suspend fun rate(answerId: String, rating: AnswerRating, sharedChat: SharedChat?): Result<Unit>
}

/** The assistant is busy or not available in this environment. */
class AssistantBusyException : Exception("The assistant can't answer right now.")

/** The assistant didn't answer in time. */
class AssistantTimeoutException : Exception("The assistant took too long to answer.")

/**
 * Too many questions: per minute, or per day when [retryAfter] is long. [retryAfter] is how long to wait,
 * null when the API didn't say.
 */
class AssistantRateLimitedException(val retryAfter: Duration?) : Exception("Too many questions to the assistant.")

/** The user's daily assistant budget is used up; [retryAfter] is the time until it resets, null when unknown. */
class AssistantBudgetExceededException(val retryAfter: Duration?) : Exception("Today's assistant limit is reached.")

/** The API already got a request with the same id. */
class AssistantDuplicateRequestException : Exception("The assistant already got this request.")

/** The model sent isn't one the API offers (any more): the question goes to the default model instead. */
class AssistantUnknownModelException : Exception("The assistant doesn't offer that model.")
