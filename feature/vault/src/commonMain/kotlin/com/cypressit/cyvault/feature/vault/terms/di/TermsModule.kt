package com.cypressit.cyvault.feature.vault.terms.di

import com.cypressit.cyvault.feature.vault.terms.data.local.DataStoreTermsAcceptanceStore
import com.cypressit.cyvault.feature.vault.terms.data.local.TermsAcceptanceStore
import com.cypressit.cyvault.feature.vault.terms.data.repository.TermsRepositoryImpl
import com.cypressit.cyvault.feature.vault.terms.domain.repository.TermsRepository
import com.cypressit.cyvault.feature.vault.terms.domain.usecase.AcceptTermsUseCase
import com.cypressit.cyvault.feature.vault.terms.domain.usecase.IsTermsAcceptedUseCase
import com.cypressit.cyvault.feature.vault.terms.presentation.viewmodel.TermsViewModel
import org.koin.core.module.dsl.viewModel
import org.koin.dsl.module

/**
 * The terms and risk notice. Part of vaultFeatureModule; public only so the app's navigation tests can load
 * it with a fake [TermsRepository].
 */
val termsModule = module {
    // Local: the app's Preferences DataStore comes from deviceModule's devicePlatformModule. The acceptance
    // belongs to the device and is needed before sign-in, so nothing here is kept per session.
    single<TermsAcceptanceStore> { DataStoreTermsAcceptanceStore(get()) }
    single<TermsRepository> { TermsRepositoryImpl(get()) }
    factory { IsTermsAcceptedUseCase(get()) }
    factory { AcceptTermsUseCase(get()) }

    // readOnly: true when the terms are opened again from the settings.
    viewModel { params -> TermsViewModel(params.get(), get(), get()) }
}
