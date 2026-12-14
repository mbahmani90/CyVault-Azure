package com.cypressit.cyvault.feature.vault.terms.data.local

import androidx.datastore.preferences.core.intPreferencesKey
import androidx.datastore.preferences.core.longPreferencesKey
import androidx.datastore.preferences.core.stringPreferencesKey
import com.cypressit.cyvault.feature.vault.fake.InMemoryPreferencesDataStore
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.test.runTest
import kotlin.test.Test
import kotlin.test.assertEquals
import kotlin.test.assertNull

class DataStoreTermsAcceptanceStoreTest {

    private val dataStore = InMemoryPreferencesDataStore()
    private val store = DataStoreTermsAcceptanceStore(dataStore)

    @Test
    fun read_beforeAccepting_isNull() = runTest {
        assertNull(store.read())
    }

    @Test
    fun save_keepsTheVersionAndTimeUnderTheTermsKeys() = runTest {
        store.save(StoredTermsAcceptance(version = 1, acceptedAtEpochMillis = 1_700_000_000_000))

        val preferences = dataStore.data.first()
        assertEquals(1, preferences[intPreferencesKey("terms-accepted-version")])
        assertEquals(1_700_000_000_000, preferences[longPreferencesKey("terms-accepted-at")])
    }

    @Test
    fun save_isReadByANewStoreOnTheSameDataStore() = runTest {
        store.save(StoredTermsAcceptance(version = 2, acceptedAtEpochMillis = 42))

        // As after an app restart: a new store reads what the DataStore kept.
        assertEquals(StoredTermsAcceptance(2, 42), DataStoreTermsAcceptanceStore(dataStore).read())
    }

    @Test
    fun save_replacesAnOlderAcceptanceAndLeavesOtherKeys() = runTest {
        val deviceKey = stringPreferencesKey("device-id-user-1")
        dataStore.updateData { it.toMutablePreferences().apply { this[deviceKey] = "device-1" } }
        store.save(StoredTermsAcceptance(version = 1, acceptedAtEpochMillis = 1))

        store.save(StoredTermsAcceptance(version = 2, acceptedAtEpochMillis = 2))

        assertEquals(StoredTermsAcceptance(2, 2), store.read())
        assertEquals("device-1", dataStore.data.first()[deviceKey])
    }

    @Test
    fun read_withOnlyTheVersionSaved_isNull() = runTest {
        dataStore.updateData {
            it.toMutablePreferences().apply { this[intPreferencesKey("terms-accepted-version")] = 1 }
        }

        assertNull(store.read())
    }
}
