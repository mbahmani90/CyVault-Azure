package com.cypressit.cyvault.feature.vault.terms.data.repository

import com.cypressit.cyvault.core.coroutines.runSuspendCatching
import com.cypressit.cyvault.feature.vault.terms.data.local.TermsAcceptanceStore
import com.cypressit.cyvault.feature.vault.terms.data.mapper.toDomain
import com.cypressit.cyvault.feature.vault.terms.data.mapper.toStored
import com.cypressit.cyvault.feature.vault.terms.domain.model.TermsAcceptance
import com.cypressit.cyvault.feature.vault.terms.domain.repository.TermsRepository

class TermsRepositoryImpl(private val store: TermsAcceptanceStore) : TermsRepository {

    // A store that can't be read counts as not accepted: the terms show again, never the other way round.
    override suspend fun acceptance(): TermsAcceptance? = runSuspendCatching { store.read()?.toDomain() }.getOrNull()

    override suspend fun saveAcceptance(acceptance: TermsAcceptance): Result<Unit> =
        runSuspendCatching { store.save(acceptance.toStored()) }
}
