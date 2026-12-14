package com.cypressit.cyvault.feature.vault.assistant.data.local

import androidx.datastore.preferences.core.stringPreferencesKey
import com.cypressit.cyvault.feature.vault.fake.InMemoryPreferencesDataStore
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.test.runTest
import kotlin.test.Test
import kotlin.test.assertEquals
import kotlin.test.assertNull

class DataStoreAssistantModelStoreTest {

    private val dataStore = InMemoryPreferencesDataStore()
    private val store = DataStoreAssistantModelStore(dataStore)

    @Test
    fun modelId_beforeSaving_isNull() = runTest {
        assertNull(store.modelId())
    }

    @Test
    fun save_keepsTheIdUnderTheAssistantModelKey() = runTest {
        store.save("gpt-5.4")

        assertEquals("gpt-5.4", store.modelId())
        assertEquals("gpt-5.4", dataStore.data.first()[stringPreferencesKey("assistant-model")])
    }

    @Test
    fun save_isReadByANewStoreOnTheSameDataStore() = runTest {
        store.save("gpt-5.4")

        // As after an app restart: a new store reads what the DataStore kept.
        assertEquals("gpt-5.4", DataStoreAssistantModelStore(dataStore).modelId())
    }

    @Test
    fun saveNull_clearsTheChoiceAndLeavesOtherKeys() = runTest {
        val deviceKey = stringPreferencesKey("device-id-user-1")
        dataStore.updateData { it.toMutablePreferences().apply { this[deviceKey] = "device-1" } }
        store.save("gpt-5.4")

        store.save(null)

        assertNull(store.modelId())
        assertEquals("device-1", dataStore.data.first()[deviceKey])
    }
}
