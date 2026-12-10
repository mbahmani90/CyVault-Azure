package com.cypressit.cyvault.feature.vault.fake

import com.cypressit.cyvault.feature.vault.assistant.domain.model.AnswerRating
import com.cypressit.cyvault.feature.vault.assistant.domain.model.AssistantAnswer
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
) : AssistantRepository {

    val questions = mutableListOf<String>()

    /** The history sent with each question, in the same order as [questions]. */
    val histories = mutableListOf<List<AssistantTurn>>()

    val ratings = mutableListOf<Rating>()

    data class Rating(val answerId: String, val rating: AnswerRating, val sharedChat: SharedChat?)

    override suspend fun ask(question: String, history: List<AssistantTurn>): Result<AssistantAnswer> {
        questions += question
        histories += history
        gate?.await()
        return error?.let { Result.failure(it) }
            ?: Result.success(AssistantAnswer(answer, id = if (answersHaveIds) "answer-${questions.size}" else null))
    }

    override suspend fun rate(answerId: String, rating: AnswerRating, sharedChat: SharedChat?): Result<Unit> {
        ratings += Rating(answerId, rating, sharedChat)
        return rateError?.let { Result.failure(it) } ?: Result.success(Unit)
    }
}
