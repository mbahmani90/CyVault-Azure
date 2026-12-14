package com.cypressit.cyvault.feature.vault.terms.domain.usecase

import com.cypressit.cyvault.feature.vault.fake.FakeTermsRepository
import com.cypressit.cyvault.feature.vault.terms.domain.model.TERMS_VERSION
import com.cypressit.cyvault.feature.vault.terms.domain.model.TermsAcceptance
import kotlinx.coroutines.test.runTest
import kotlin.test.Test
import kotlin.test.assertEquals
import kotlin.test.assertFalse
import kotlin.test.assertTrue
import kotlin.time.Clock
import kotlin.time.Instant

class TermsUseCasesTest {

    private val repository = FakeTermsRepository()
    private val now = Instant.fromEpochMilliseconds(1_765_700_000_000)
    private val clock = object : Clock {
        override fun now(): Instant = now
    }

    @Test
    fun isAccepted_withNothingSaved_isFalse() = runTest {
        assertFalse(IsTermsAcceptedUseCase(repository)())
    }

    @Test
    fun isAccepted_withTheCurrentVersion_isTrue() = runTest {
        repository.saved = TermsAcceptance(TERMS_VERSION, now)

        assertTrue(IsTermsAcceptedUseCase(repository)())
    }

    @Test
    fun isAccepted_withAnOlderVersion_isFalse() = runTest {
        repository.saved = TermsAcceptance(TERMS_VERSION - 1, now)

        assertFalse(IsTermsAcceptedUseCase(repository)())
    }

    @Test
    fun isAccepted_withAnotherVersion_isFalse() = runTest {
        // After going back to an app that shows an older text: that text is accepted again.
        repository.saved = TermsAcceptance(TERMS_VERSION + 1, now)

        assertFalse(IsTermsAcceptedUseCase(repository)())
    }

    @Test
    fun accept_savesTheCurrentVersionAtTheClocksTime() = runTest {
        repository.saved = TermsAcceptance(TERMS_VERSION - 1, Instant.fromEpochMilliseconds(0))

        assertTrue(AcceptTermsUseCase(repository, clock)().isSuccess)

        assertEquals(TermsAcceptance(TERMS_VERSION, now), repository.saved)
        assertTrue(IsTermsAcceptedUseCase(repository)())
    }

    @Test
    fun accept_whenSavingFails_isAFailure() = runTest {
        repository.saveError = IllegalStateException()

        assertTrue(AcceptTermsUseCase(repository, clock)().isFailure)
        assertFalse(IsTermsAcceptedUseCase(repository)())
    }
}
