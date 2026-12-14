package com.cypressit.cyvault.feature.vault.assistant.domain.usecase

import com.cypressit.cyvault.feature.vault.assistant.domain.model.AssistantAnswer
import com.cypressit.cyvault.feature.vault.assistant.domain.model.AssistantQuestion
import com.cypressit.cyvault.feature.vault.assistant.domain.model.AssistantTurn
import com.cypressit.cyvault.feature.vault.assistant.domain.model.forApi
import com.cypressit.cyvault.feature.vault.assistant.domain.repository.AssistantRepository
import com.cypressit.cyvault.feature.vault.assistant.domain.repository.AssistantUnknownModelException

class AskAssistantUseCase(private val repository: AssistantRepository) {
    /**
     * Sends [question], trimmed, with the last few turns of [history] (oldest first) so a follow-up
     * like "what about October?" makes sense. A blank or too long question fails without calling the API.
     * It goes to the user's saved model, or the default when there's none. When the API no longer knows the
     * saved model, the choice is cleared and the failure returned: the next question goes to the default.
     */
    suspend operator fun invoke(question: String, history: List<AssistantTurn> = emptyList()): Result<AssistantAnswer> {
        val trimmed = question.trim()
        if (trimmed.isEmpty() || trimmed.length > AssistantQuestion.MAX_LENGTH) {
            return Result.failure(
                IllegalArgumentException("The question must be 1-${AssistantQuestion.MAX_LENGTH} characters."),
            )
        }
        return repository.ask(trimmed, history.forApi(), repository.savedModelId())
            .onFailure { if (it is AssistantUnknownModelException) repository.saveModelId(null) }
    }
}
