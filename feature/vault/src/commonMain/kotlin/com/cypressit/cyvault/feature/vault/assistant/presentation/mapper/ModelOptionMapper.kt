package com.cypressit.cyvault.feature.vault.assistant.presentation.mapper

import com.cypressit.cyvault.feature.vault.assistant.domain.model.AssistantModel
import com.cypressit.cyvault.feature.vault.assistant.domain.model.AssistantModels
import com.cypressit.cyvault.feature.vault.assistant.presentation.model.ModelOptionUi

fun AssistantModel.toOptionUi(): ModelOptionUi = ModelOptionUi(id = id, label = label)

/** The dropdown's options, in the API's order. */
fun AssistantModels.toOptionsUi(): List<ModelOptionUi> = models.map { it.toOptionUi() }
