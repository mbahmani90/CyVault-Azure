package com.cypressit.cyvault.feature.vault.assistant.presentation.mapper

import com.cypressit.cyvault.feature.vault.assistant.domain.model.AssistantModel
import com.cypressit.cyvault.feature.vault.assistant.domain.model.AssistantModels
import com.cypressit.cyvault.feature.vault.assistant.presentation.model.ModelOptionUi
import kotlin.test.Test
import kotlin.test.assertEquals

class ModelOptionMapperTest {

    @Test
    fun models_becomeTheOptionsInOrder() {
        val models = AssistantModels(
            defaultId = "gpt-5.4-mini",
            models = listOf(AssistantModel("gpt-5.4", "GPT-5.4"), AssistantModel("gpt-5.4-mini", "GPT-5.4 mini")),
        )

        assertEquals(
            listOf(ModelOptionUi("gpt-5.4", "GPT-5.4"), ModelOptionUi("gpt-5.4-mini", "GPT-5.4 mini")),
            models.toOptionsUi(),
        )
    }
}
