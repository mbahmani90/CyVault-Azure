package com.cypressit.cyvault.feature.vault.assistant.domain.usecase

import com.cypressit.cyvault.feature.vault.assistant.domain.model.AssistantAnswer
import com.cypressit.cyvault.feature.vault.assistant.domain.model.AssistantQuestion
import com.cypressit.cyvault.feature.vault.assistant.domain.model.AssistantTurn
import com.cypressit.cyvault.feature.vault.assistant.domain.repository.AssistantRepository

class AskAssistantUseCase(private val repository: AssistantRepository) {
    /**
     * Sends [question], trimmed, with the last few turns of [history] (oldest first) so a follow-up
     * like "what about October?" makes sense. A blank or too long question fails without calling the API.
     */
    suspend operator fun invoke(question: String, history: List<AssistantTurn> = emptyList()): Result<AssistantAnswer> {
        val trimmed = question.trim()
        if (trimmed.isEmpty() || trimmed.length > AssistantQuestion.MAX_LENGTH) {
            return Result.failure(
                IllegalArgumentException("The question must be 1-${AssistantQuestion.MAX_LENGTH} characters."),
            )
        }
        val recent = history.takeLast(AssistantQuestion.MAX_HISTORY_TURNS)
            .map { it.copy(answer = it.answer.take(AssistantQuestion.MAX_ANSWER_LENGTH)) }
        return repository.ask(trimmed, recent)
    }
}
