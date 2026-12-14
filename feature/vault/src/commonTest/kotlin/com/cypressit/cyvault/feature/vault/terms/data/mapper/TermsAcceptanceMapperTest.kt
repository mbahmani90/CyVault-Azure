package com.cypressit.cyvault.feature.vault.terms.data.mapper

import com.cypressit.cyvault.feature.vault.terms.data.local.StoredTermsAcceptance
import com.cypressit.cyvault.feature.vault.terms.domain.model.TermsAcceptance
import kotlin.test.Test
import kotlin.test.assertEquals
import kotlin.time.Instant

class TermsAcceptanceMapperTest {

    private val stored = StoredTermsAcceptance(version = 3, acceptedAtEpochMillis = 1_765_700_000_123)
    private val domain = TermsAcceptance(version = 3, acceptedAt = Instant.fromEpochMilliseconds(1_765_700_000_123))

    @Test
    fun toDomain_keepsTheVersionAndTheTimeToTheMillisecond() {
        assertEquals(domain, stored.toDomain())
    }

    @Test
    fun toStored_isTheReverse() {
        assertEquals(stored, domain.toStored())
    }
}
