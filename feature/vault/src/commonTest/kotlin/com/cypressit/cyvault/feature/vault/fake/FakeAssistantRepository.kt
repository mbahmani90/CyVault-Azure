package com.cypressit.cyvault.feature.vault.fake

import com.cypressit.cyvault.feature.vault.assistant.domain.model.AssistantAnswer
import com.cypressit.cyvault.feature.vault.assistant.domain.repository.AssistantRepository
import kotlinx.coroutines.CompletableDeferred

/** Answers with [answer] or fails with [error]; [gate], when set, holds the answer until completed. */
class FakeAssistantRepository(
    var answer: String = "You spent 12.50 EUR on fruit.",
    var error: Throwable? = null,
    var gate: CompletableDeferred<Unit>? = null,
) : AssistantRepository {

    val questions = mutableListOf<String>()

    override suspend fun ask(question: String): Result<AssistantAnswer> {
        questions += question
        gate?.await()
        return error?.let { Result.failure(it) } ?: Result.success(AssistantAnswer(answer))
    }
}
