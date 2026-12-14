package com.cypressit.cyvault.feature.vault.fake

import com.cypressit.cyvault.feature.vault.terms.domain.model.TermsAcceptance
import com.cypressit.cyvault.feature.vault.terms.domain.repository.TermsRepository

/** Keeps the acceptance in memory; [saveError] makes saving fail. */
class FakeTermsRepository(
    var saved: TermsAcceptance? = null,
    var saveError: Throwable? = null,
) : TermsRepository {

    var saveCalls = 0
        private set

    override suspend fun acceptance(): TermsAcceptance? = saved

    override suspend fun saveAcceptance(acceptance: TermsAcceptance): Result<Unit> {
        saveCalls++
        saveError?.let { return Result.failure(it) }
        saved = acceptance
        return Result.success(Unit)
    }
}
