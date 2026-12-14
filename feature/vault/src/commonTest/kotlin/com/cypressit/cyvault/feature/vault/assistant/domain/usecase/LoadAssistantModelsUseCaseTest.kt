package com.cypressit.cyvault.feature.vault.assistant.domain.usecase

import com.cypressit.cyvault.feature.vault.fake.FakeAssistantRepository
import kotlinx.coroutines.test.runTest
import kotlin.test.Test
import kotlin.test.assertEquals
import kotlin.test.assertNull
import kotlin.test.assertTrue

class LoadAssistantModelsUseCaseTest {

    private val repository = FakeAssistantRepository()
    private val loadModels = LoadAssistantModelsUseCase(repository)

    @Test
    fun noSavedChoice_selectsTheDefault() = runTest {
        val models = loadModels().getOrThrow()

        assertEquals("gpt-5.4-mini", models.selectedId)
        assertEquals(listOf("GPT-5.4 mini", "GPT-5.4"), models.models.map { it.label })
    }

    @Test
    fun savedChoiceStillOffered_isSelected() = runTest {
        repository.savedModel = "gpt-5.4"

        assertEquals("gpt-5.4", loadModels().getOrThrow().selectedId)
        assertEquals("gpt-5.4", repository.savedModel)
    }

    @Test
    fun staleSavedChoice_fallsBackToTheDefaultAndIsCleared() = runTest {
        repository.savedModel = "gpt-retired"

        val models = loadModels().getOrThrow()

        assertEquals("gpt-5.4-mini", models.selectedId)
        assertNull(repository.savedModel)
    }

    @Test
    fun modelsCallFails_isAFailureAndKeepsTheSavedChoice() = runTest {
        repository.savedModel = "gpt-5.4"
        repository.modelsError = IllegalStateException()

        assertTrue(loadModels().isFailure)
        assertEquals("gpt-5.4", repository.savedModel)
    }
}
