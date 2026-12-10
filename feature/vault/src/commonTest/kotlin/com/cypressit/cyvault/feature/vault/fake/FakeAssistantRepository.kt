package com.cypressit.cyvault.feature.vault.fake

import com.cypressit.cyvault.feature.vault.assistant.domain.model.AssistantAnswer
import com.cypressit.cyvault.feature.vault.assistant.domain.model.AssistantTurn
import com.cypressit.cyvault.feature.vault.assistant.domain.repository.AssistantRepository
import kotlinx.coroutines.CompletableDeferred

/** Answers with [answer] or fails with [error]; [gate], when set, holds the answer until completed. */
class FakeAssistantRepository(
    var answer: String = "You spent 12.50 EUR on fruit.",
    var error: Throwable? = null,
    var gate: CompletableDeferred<Unit>? = null,
) : AssistantRepository {

    val questions = mutableListOf<String>()

    /** The history sent with each question, in the same order as [questions]. */
    val histories = mutableListOf<List<AssistantTurn>>()

    override suspend fun ask(question: String, history: List<AssistantTurn>): Result<AssistantAnswer> {
        questions += question
        histories += history
        gate?.await()
        return error?.let { Result.failure(it) } ?: Result.success(AssistantAnswer(answer))
    }
}
