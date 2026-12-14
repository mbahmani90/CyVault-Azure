package com.cypressit.cyvault.feature.vault.assistant.domain.usecase

import com.cypressit.cyvault.feature.vault.assistant.domain.model.AssistantModels
import com.cypressit.cyvault.feature.vault.assistant.domain.repository.AssistantRepository

class LoadAssistantModelsUseCase(private val repository: AssistantRepository) {
    /**
     * The models the user may pick, with the one questions go to selected: the saved choice when the API
     * still offers it. A saved id the API no longer offers is cleared, so it's never sent again.
     */
    suspend operator fun invoke(): Result<AssistantModels> = repository.models().map { models ->
        val saved = repository.savedModelId() ?: return@map models
        if (models.models.any { it.id == saved }) {
            models.copy(selectedId = saved)
        } else {
            repository.saveModelId(null)
            models
        }
    }
}
