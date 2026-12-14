package com.cypressit.cyvault.feature.vault.assistant.domain.usecase

import com.cypressit.cyvault.feature.vault.assistant.domain.repository.AssistantRepository

class SaveAssistantModelUseCase(private val repository: AssistantRepository) {
    /**
     * Saves [modelId] as the model for the next questions. Picking [defaultId] clears the choice, so nothing
     * is sent and the API's default applies, even if the default changes later.
     */
    suspend operator fun invoke(modelId: String, defaultId: String): Result<Unit> =
        repository.saveModelId(modelId.takeIf { it != defaultId })
}
