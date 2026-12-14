package com.cypressit.cyvault.feature.vault.fake

import com.cypressit.cyvault.feature.vault.assistant.domain.model.AnswerRating
import com.cypressit.cyvault.feature.vault.assistant.domain.model.AssistantAnswer
import com.cypressit.cyvault.feature.vault.assistant.domain.model.AssistantModel
import com.cypressit.cyvault.feature.vault.assistant.domain.model.AssistantModels
import com.cypressit.cyvault.feature.vault.assistant.domain.model.AssistantTurn
import com.cypressit.cyvault.feature.vault.assistant.domain.model.SharedChat
import com.cypressit.cyvault.feature.vault.assistant.domain.repository.AssistantRepository
import kotlinx.coroutines.CompletableDeferred

/**
 * Answers with [answer] or fails with [error]; [gate], when set, holds the answer until completed.
 * The n-th answer has the id "answer-n", or none when [answersHaveIds] is false. Rating fails with [rateError].
 */
class FakeAssistantRepository(
    var answer: String = "You spent 12.50 EUR on fruit.",
    var error: Throwable? = null,
    var gate: CompletableDeferred<Unit>? = null,
    var answersHaveIds: Boolean = true,
    var rateError: Throwable? = null,
    var models: AssistantModels = DEFAULT_MODELS,
    var modelsError: Throwable? = null,
    /** The user's saved model choice; null is the default. */
    var savedModel: String? = null,
    var saveError: Throwable? = null,
) : AssistantRepository {

    /** The model sent with each question, in the same order as [questions]; null is the default. */
    val sentModels = mutableListOf<String?>()

    var modelsCalls = 0

    val questions = mutableListOf<String>()

    /** The history sent with each question, in the same order as [questions]. */
    val histories = mutableListOf<List<AssistantTurn>>()

    val ratings = mutableListOf<Rating>()

    data class Rating(val answerId: String, val rating: AnswerRating, val sharedChat: SharedChat?)

    override suspend fun ask(question: String, history: List<AssistantTurn>, model: String?): Result<AssistantAnswer> {
        questions += question
        histories += history
        sentModels += model
        gate?.await()
        return error?.let { Result.failure(it) }
            ?: Result.success(AssistantAnswer(answer, id = if (answersHaveIds) "answer-${questions.size}" else null))
    }

    override suspend fun models(): Result<AssistantModels> {
        modelsCalls++
        return modelsError?.let { Result.failure(it) } ?: Result.success(models)
    }

    override suspend fun savedModelId(): String? = savedModel

    override suspend fun saveModelId(modelId: String?): Result<Unit> {
        saveError?.let { return Result.failure(it) }
        savedModel = modelId
        return Result.success(Unit)
    }

    override suspend fun rate(answerId: String, rating: AnswerRating, sharedChat: SharedChat?): Result<Unit> {
        ratings += Rating(answerId, rating, sharedChat)
        return rateError?.let { Result.failure(it) } ?: Result.success(Unit)
    }

    companion object {
        val DEFAULT_MODELS = AssistantModels(
            defaultId = "gpt-5.4-mini",
            models = listOf(AssistantModel("gpt-5.4-mini", "GPT-5.4 mini"), AssistantModel("gpt-5.4", "GPT-5.4")),
        )
    }
}
