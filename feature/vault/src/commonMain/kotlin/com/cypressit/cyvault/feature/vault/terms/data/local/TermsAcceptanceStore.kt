package com.cypressit.cyvault.feature.vault.terms.data.local

import androidx.datastore.core.DataStore
import androidx.datastore.preferences.core.Preferences
import androidx.datastore.preferences.core.edit
import androidx.datastore.preferences.core.intPreferencesKey
import androidx.datastore.preferences.core.longPreferencesKey
import kotlinx.coroutines.flow.first

/** The terms acceptance as the store keeps it: plain values, mapped to the domain in data/mapper. */
data class StoredTermsAcceptance(val version: Int, val acceptedAtEpochMillis: Long)

/** The terms acceptance on this device, kept across app restarts. */
interface TermsAcceptanceStore {
    /** The saved acceptance, or null when the terms were never accepted on this device. */
    suspend fun read(): StoredTermsAcceptance?

    suspend fun save(acceptance: StoredTermsAcceptance)
}

/**
 * Keeps the acceptance in the app's Preferences DataStore (the one the device IDs use: only one instance may
 * exist per file), under [VERSION_KEY] and [ACCEPTED_AT_KEY].
 */
class DataStoreTermsAcceptanceStore(private val dataStore: DataStore<Preferences>) : TermsAcceptanceStore {

    override suspend fun read(): StoredTermsAcceptance? {
        val preferences = dataStore.data.first()
        val version = preferences[VERSION_KEY] ?: return null
        val acceptedAt = preferences[ACCEPTED_AT_KEY] ?: return null
        return StoredTermsAcceptance(version, acceptedAt)
    }

    override suspend fun save(acceptance: StoredTermsAcceptance) {
        dataStore.edit {
            it[VERSION_KEY] = acceptance.version
            it[ACCEPTED_AT_KEY] = acceptance.acceptedAtEpochMillis
        }
    }

    private companion object {
        val VERSION_KEY = intPreferencesKey("terms-accepted-version")
        val ACCEPTED_AT_KEY = longPreferencesKey("terms-accepted-at")
    }
}
