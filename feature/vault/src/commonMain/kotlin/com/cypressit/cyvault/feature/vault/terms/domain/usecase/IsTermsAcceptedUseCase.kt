package com.cypressit.cyvault.feature.vault.terms.domain.usecase

import com.cypressit.cyvault.feature.vault.terms.domain.model.TERMS_VERSION
import com.cypressit.cyvault.feature.vault.terms.domain.repository.TermsRepository

class IsTermsAcceptedUseCase(private val repository: TermsRepository) {
    /**
     * True only when this device accepted the current [TERMS_VERSION]. Any other version, no acceptance or an
     * unreadable store means the terms show again.
     */
    suspend operator fun invoke(): Boolean = repository.acceptance()?.version == TERMS_VERSION
}
