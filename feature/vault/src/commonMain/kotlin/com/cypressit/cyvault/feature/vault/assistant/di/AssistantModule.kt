package com.cypressit.cyvault.feature.vault.assistant.di

import com.cypressit.cyvault.feature.vault.assistant.data.remote.AssistantApiService
import com.cypressit.cyvault.feature.vault.assistant.data.repository.AssistantRepositoryImpl
import com.cypressit.cyvault.feature.vault.assistant.domain.repository.AssistantRepository
import com.cypressit.cyvault.feature.vault.assistant.domain.usecase.AskAssistantUseCase
import com.cypressit.cyvault.feature.vault.assistant.domain.usecase.RateAnswerUseCase
import com.cypressit.cyvault.feature.vault.assistant.presentation.viewmodel.AssistantViewModel
import com.cypressit.cyvault.feature.vault.di.UserSession
import com.cypressit.cyvault.feature.vault.home.data.remote.CyVaultApiConfig
import org.koin.core.module.dsl.viewModelOf
import org.koin.core.scope.Scope
import org.koin.dsl.module

internal val assistantModule = module {
    // Remote (AuthClient comes from :auth's authClientModule)
    single { AssistantApiService(get(), get(), apiConfig()) }

    // The conversation belongs to the signed-in user, so it ends with their session.
    scope(UserSession.qualifier) {
        factory<AssistantRepository> { AssistantRepositoryImpl(get()) }
        factory { AskAssistantUseCase(get()) }
        factory { RateAnswerUseCase(get()) }
        viewModelOf(::AssistantViewModel)
    }
}

/** The app registers its build's config; without one, the production API. */
private fun Scope.apiConfig(): CyVaultApiConfig = getOrNull() ?: CyVaultApiConfig.Production
