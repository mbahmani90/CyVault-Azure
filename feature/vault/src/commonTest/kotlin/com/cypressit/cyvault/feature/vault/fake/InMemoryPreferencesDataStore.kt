package com.cypressit.cyvault.feature.vault.fake

import androidx.datastore.core.DataStore
import androidx.datastore.preferences.core.Preferences
import androidx.datastore.preferences.core.emptyPreferences
import kotlinx.coroutines.flow.Flow
import kotlinx.coroutines.flow.MutableStateFlow

/** A Preferences DataStore in memory: what a file-backed one does, without a file. */
class InMemoryPreferencesDataStore : DataStore<Preferences> {

    private val preferences = MutableStateFlow(emptyPreferences())

    override val data: Flow<Preferences> = preferences

    override suspend fun updateData(transform: suspend (t: Preferences) -> Preferences): Preferences =
        transform(preferences.value).also { preferences.value = it }
}
