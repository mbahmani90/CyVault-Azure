package com.cypressit.cyvault.feature.vault.assistant.presentation.viewmodel

import androidx.lifecycle.ViewModel
import androidx.lifecycle.viewModelScope
import com.cypressit.cyvault.core.presentation.MviViewModel
import com.cypressit.cyvault.feature.vault.assistant.domain.model.AssistantQuestion
import com.cypressit.cyvault.feature.vault.assistant.domain.model.AssistantTurn
import com.cypressit.cyvault.feature.vault.assistant.domain.repository.AssistantBusyException
import com.cypressit.cyvault.feature.vault.assistant.domain.repository.AssistantTimeoutException
import com.cypressit.cyvault.feature.vault.assistant.domain.usecase.AskAssistantUseCase
import com.cypressit.cyvault.feature.vault.assistant.presentation.mapper.toChatMessage
import com.cypressit.cyvault.feature.vault.assistant.presentation.mapper.toQuestionMessage
import kotlinx.coroutines.channels.Channel
import kotlinx.coroutines.flow.Flow
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.receiveAsFlow
import kotlinx.coroutines.flow.update
import kotlinx.coroutines.launch

/**
 * The assistant tab: the user asks about their money and the answers appear as a conversation.
 * Each question goes to the API with the earlier turns, so follow-ups like "what about October?" work.
 */
class AssistantViewModel(
    private val askAssistant: AskAssistantUseCase,
) : ViewModel(), MviViewModel<AssistantState, AssistantIntent, AssistantEffect> {

    private val _state = MutableStateFlow(AssistantState())
    override val state: StateFlow<AssistantState> = _state.asStateFlow()

    private val _effect = Channel<AssistantEffect>(Channel.BUFFERED)
    override val effect: Flow<AssistantEffect> = _effect.receiveAsFlow()

    private var nextMessageId = 0L

    /** The answered questions so far, oldest first, as the API should see them. */
    private val history = mutableListOf<AssistantTurn>()

    override fun onIntent(intent: AssistantIntent) {
        when (intent) {
            // Capped as typed, so the API's length limit is never the reason a question fails.
            is AssistantIntent.QuestionChanged ->
                _state.update { it.copy(question = intent.value.take(AssistantQuestion.MAX_LENGTH)) }
            AssistantIntent.SendQuestion -> ask(_state.value.question)
            is AssistantIntent.SuggestionClicked -> ask(intent.question)
        }
    }

    private fun ask(text: String) {
        val question = text.trim()
        if (question.isEmpty() || question.length > AssistantQuestion.MAX_LENGTH || _state.value.isAsking) return

        val questionMessage = question.toQuestionMessage(nextMessageId++)
        _state.update { it.copy(messages = it.messages + questionMessage, question = "", isAsking = true) }

        viewModelScope.launch {
            askAssistant(question, history.toList())
                .onSuccess { answer ->
                    history += AssistantTurn(question, answer.text)
                    _state.update {
                        it.copy(
                            messages = it.messages + answer.toChatMessage(nextMessageId++),
                            isAsking = false,
                        )
                    }
                }
                .onFailure { error ->
                    // The question leaves the conversation and goes back to the field, unless the
                    // user has started typing another one.
                    _state.update { state ->
                        state.copy(
                            messages = state.messages - questionMessage,
                            question = state.question.ifEmpty { question },
                            isAsking = false,
                        )
                    }
                    val reason = when (error) {
                        is AssistantBusyException -> AssistantError.Busy
                        is AssistantTimeoutException -> AssistantError.TimedOut
                        else -> AssistantError.Failed
                    }
                    _effect.send(AssistantEffect.AskFailed(reason))
                }
        }
    }
}
