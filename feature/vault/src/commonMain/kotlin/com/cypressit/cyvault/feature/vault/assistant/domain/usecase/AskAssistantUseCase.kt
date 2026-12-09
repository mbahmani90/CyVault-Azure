package com.cypressit.cyvault.feature.vault.assistant.domain.usecase

import com.cypressit.cyvault.feature.vault.assistant.domain.model.AssistantAnswer
import com.cypressit.cyvault.feature.vault.assistant.domain.model.AssistantQuestion
import com.cypressit.cyvault.feature.vault.assistant.domain.repository.AssistantRepository

class AskAssistantUseCase(private val repository: AssistantRepository) {
    /** Sends [question], trimmed; a blank or too long one fails without calling the API. */
    suspend operator fun invoke(question: String): Result<AssistantAnswer> {
        val trimmed = question.trim()
        if (trimmed.isEmpty() || trimmed.length > AssistantQuestion.MAX_LENGTH) {
            return Result.failure(
                IllegalArgumentException("The question must be 1-${AssistantQuestion.MAX_LENGTH} characters."),
            )
        }
        return repository.ask(trimmed)
    }
}
