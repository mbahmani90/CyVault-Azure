package com.cypressit.cyvault.feature.vault.assistant.domain.usecase

import com.cypressit.cyvault.feature.vault.fake.FakeAssistantRepository
import kotlinx.coroutines.test.runTest
import kotlin.test.Test
import kotlin.test.assertEquals
import kotlin.test.assertNull
import kotlin.test.assertTrue

class SaveAssistantModelUseCaseTest {

    private val repository = FakeAssistantRepository()
    private val saveModel = SaveAssistantModelUseCase(repository)

    @Test
    fun anotherModel_isSaved() = runTest {
        assertTrue(saveModel("gpt-5.4", defaultId = "gpt-5.4-mini").isSuccess)

        assertEquals("gpt-5.4", repository.savedModel)
    }

    @Test
    fun theDefault_clearsTheChoice() = runTest {
        repository.savedModel = "gpt-5.4"

        saveModel("gpt-5.4-mini", defaultId = "gpt-5.4-mini")

        assertNull(repository.savedModel)
    }

    @Test
    fun storeFailure_isAFailure() = runTest {
        repository.saveError = IllegalStateException()

        assertTrue(saveModel("gpt-5.4", defaultId = "gpt-5.4-mini").isFailure)
    }
}
