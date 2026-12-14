package com.cypressit.cyvault.feature.vault.terms.presentation.viewmodel

import androidx.lifecycle.ViewModel
import androidx.lifecycle.viewModelScope
import com.cypressit.cyvault.core.presentation.MviViewModel
import com.cypressit.cyvault.feature.vault.terms.domain.model.TermsSection
import com.cypressit.cyvault.feature.vault.terms.domain.usecase.AcceptTermsUseCase
import com.cypressit.cyvault.feature.vault.terms.domain.usecase.IsTermsAcceptedUseCase
import com.cypressit.cyvault.feature.vault.terms.presentation.mapper.toUi
import kotlinx.coroutines.channels.Channel
import kotlinx.coroutines.flow.Flow
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.receiveAsFlow
import kotlinx.coroutines.flow.update
import kotlinx.coroutines.launch

/**
 * The terms and risk notice. On the app's first screen it checks whether this device accepted the current
 * version: if so it goes straight on, otherwise the user must tick the box and accept. With [readOnly] it only
 * shows the text again, from the settings.
 */
class TermsViewModel(
    readOnly: Boolean,
    private val isTermsAccepted: IsTermsAcceptedUseCase,
    private val acceptTerms: AcceptTermsUseCase,
) : ViewModel(), MviViewModel<TermsState, TermsIntent, TermsEffect> {

    private val _state = MutableStateFlow(
        TermsState(sections = TermsSection.entries.toUi(), isReadOnly = readOnly, isChecking = !readOnly),
    )
    override val state: StateFlow<TermsState> = _state.asStateFlow()

    private val _effect = Channel<TermsEffect>(Channel.BUFFERED)
    override val effect: Flow<TermsEffect> = _effect.receiveAsFlow()

    init {
        if (!readOnly) checkAccepted()
    }

    override fun onIntent(intent: TermsIntent) {
        when (intent) {
            is TermsIntent.AgreedChanged -> _state.update {
                if (it.showsAcceptance && !it.isSaving) it.copy(isAgreed = intent.agreed) else it
            }
            TermsIntent.Accept -> accept()
        }
    }

    private fun checkAccepted() {
        viewModelScope.launch {
            if (isTermsAccepted()) {
                // Stays checking: the screen shows nothing while the app moves on.
                _effect.send(TermsEffect.Continue)
            } else {
                _state.update { it.copy(isChecking = false) }
            }
        }
    }

    private fun accept() {
        if (!_state.value.isAcceptEnabled) return
        _state.update { it.copy(isSaving = true) }
        viewModelScope.launch {
            acceptTerms()
                .onSuccess { _effect.send(TermsEffect.Continue) }
                .onFailure {
                    _state.update { it.copy(isSaving = false) }
                    _effect.send(TermsEffect.SaveFailed)
                }
        }
    }
}
