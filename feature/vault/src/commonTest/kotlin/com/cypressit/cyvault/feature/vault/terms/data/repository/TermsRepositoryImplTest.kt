package com.cypressit.cyvault.feature.vault.terms.data.repository

import com.cypressit.cyvault.feature.vault.fake.InMemoryPreferencesDataStore
import com.cypressit.cyvault.feature.vault.terms.data.local.DataStoreTermsAcceptanceStore
import com.cypressit.cyvault.feature.vault.terms.data.local.StoredTermsAcceptance
import com.cypressit.cyvault.feature.vault.terms.data.local.TermsAcceptanceStore
import com.cypressit.cyvault.feature.vault.terms.domain.model.TermsAcceptance
import kotlinx.coroutines.test.runTest
import kotlin.test.Test
import kotlin.test.assertEquals
import kotlin.test.assertNull
import kotlin.test.assertTrue
import kotlin.time.Instant

class TermsRepositoryImplTest {

    private val acceptance = TermsAcceptance(version = 1, acceptedAt = Instant.fromEpochMilliseconds(1_000))

    @Test
    fun saveAcceptance_isReadBackAfterARestart() = runTest {
        val dataStore = InMemoryPreferencesDataStore()

        assertTrue(TermsRepositoryImpl(DataStoreTermsAcceptanceStore(dataStore)).saveAcceptance(acceptance).isSuccess)

        assertEquals(acceptance, TermsRepositoryImpl(DataStoreTermsAcceptanceStore(dataStore)).acceptance())
    }

    @Test
    fun acceptance_whenTheStoreCantBeRead_isNull() = runTest {
        assertNull(TermsRepositoryImpl(BrokenStore).acceptance())
    }

    @Test
    fun saveAcceptance_whenTheStoreFails_isAFailure() = runTest {
        assertTrue(TermsRepositoryImpl(BrokenStore).saveAcceptance(acceptance).isFailure)
    }

    private object BrokenStore : TermsAcceptanceStore {
        override suspend fun read(): StoredTermsAcceptance? = throw IllegalStateException("unreadable")
        override suspend fun save(acceptance: StoredTermsAcceptance) = throw IllegalStateException("read-only")
    }
}
