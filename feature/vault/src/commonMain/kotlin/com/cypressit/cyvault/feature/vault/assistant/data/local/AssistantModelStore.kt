package com.cypressit.cyvault.feature.vault.assistant.data.local

import androidx.datastore.core.DataStore
import androidx.datastore.preferences.core.Preferences
import androidx.datastore.preferences.core.edit
import androidx.datastore.preferences.core.stringPreferencesKey
import kotlinx.coroutines.flow.first

/** The chat model the user picked for the assistant, kept across app restarts. One choice per device. */
interface AssistantModelStore {
    /** The saved model id, or null when the user never picked one (or picked the default). */
    suspend fun modelId(): String?

    /** Saves [modelId]; null clears the choice, so questions go to the API's default. */
    suspend fun save(modelId: String?)
}

/**
 * Keeps the choice in the app's Preferences DataStore (the one the device IDs use: only one instance may
 * exist per file), under [KEY].
 */
class DataStoreAssistantModelStore(private val dataStore: DataStore<Preferences>) : AssistantModelStore {

    override suspend fun modelId(): String? = dataStore.data.first()[KEY]

    override suspend fun save(modelId: String?) {
        dataStore.edit { if (modelId == null) it.remove(KEY) else it[KEY] = modelId }
    }

    private companion object {
        val KEY = stringPreferencesKey("assistant-model")
    }
}
