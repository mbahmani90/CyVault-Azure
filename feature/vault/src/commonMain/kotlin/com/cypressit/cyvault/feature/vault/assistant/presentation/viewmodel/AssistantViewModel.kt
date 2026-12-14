package com.cypressit.cyvault.feature.vault.assistant.presentation.viewmodel

import androidx.lifecycle.ViewModel
import androidx.lifecycle.viewModelScope
import com.cypressit.cyvault.core.presentation.MviViewModel
import com.cypressit.cyvault.feature.vault.assistant.domain.model.AnswerRating
import com.cypressit.cyvault.feature.vault.assistant.domain.model.AssistantModels
import com.cypressit.cyvault.feature.vault.assistant.domain.model.AssistantQuestion
import com.cypressit.cyvault.feature.vault.assistant.domain.model.AssistantTurn
import com.cypressit.cyvault.feature.vault.assistant.domain.model.SharedChat
import com.cypressit.cyvault.feature.vault.assistant.domain.repository.AssistantBudgetExceededException
import com.cypressit.cyvault.feature.vault.assistant.domain.repository.AssistantBusyException
import com.cypressit.cyvault.feature.vault.assistant.domain.repository.AssistantRateLimitedException
import com.cypressit.cyvault.feature.vault.assistant.domain.repository.AssistantTimeoutException
import com.cypressit.cyvault.feature.vault.assistant.domain.repository.AssistantUnknownModelException
import com.cypressit.cyvault.feature.vault.assistant.domain.usecase.AskAssistantUseCase
import com.cypressit.cyvault.feature.vault.assistant.domain.usecase.LoadAssistantModelsUseCase
import com.cypressit.cyvault.feature.vault.assistant.domain.usecase.RateAnswerUseCase
import com.cypressit.cyvault.feature.vault.assistant.domain.usecase.SaveAssistantModelUseCase
import com.cypressit.cyvault.feature.vault.assistant.presentation.mapper.toChatMessage
import com.cypressit.cyvault.feature.vault.assistant.presentation.mapper.toOptionsUi
import com.cypressit.cyvault.feature.vault.assistant.presentation.mapper.toQuestionMessage
import com.cypressit.cyvault.feature.vault.assistant.presentation.mapper.toRatingUi
import com.cypressit.cyvault.feature.vault.assistant.presentation.model.ChatMessageUi
import kotlinx.coroutines.Job
import kotlinx.coroutines.channels.Channel
import kotlinx.coroutines.flow.Flow
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.receiveAsFlow
import kotlinx.coroutines.flow.update
import kotlinx.coroutines.launch
import kotlin.time.Duration.Companion.minutes

/**
 * The assistant tab: the user asks about their money and the answers appear as a conversation.
 * Each question goes to the API with the earlier turns, so follow-ups like "what about October?" work.
 * Each answer can be liked or disliked; with a dislike, the user may share the chat to help improve
 * the assistant. The settings icon opens a dialog to pick the chat model for the next questions, with a link
 * to the terms and risk notice.
 */
class AssistantViewModel(
    private val askAssistant: AskAssistantUseCase,
    private val rateAnswer: RateAnswerUseCase,
    private val loadModels: LoadAssistantModelsUseCase,
    private val saveModel: SaveAssistantModelUseCase,
) : ViewModel(), MviViewModel<AssistantState, AssistantIntent, AssistantEffect> {

    private val _state = MutableStateFlow(AssistantState())
    override val state: StateFlow<AssistantState> = _state.asStateFlow()

    private val _effect = Channel<AssistantEffect>(Channel.BUFFERED)
    override val effect: Flow<AssistantEffect> = _effect.receiveAsFlow()

    private var nextMessageId = 0L

    /** The answered questions so far, oldest first, as the API should see them. */
    private val history = mutableListOf<AssistantTurn>()

    /** What each rateable answer's message needs to be rated or shared, by message id. */
    private val rateable = mutableMapOf<Long, RateableAnswer>()

    /** The rating the answer with the open share dialog had before the dislike, to go back to on failure. */
    private var ratingBeforeDislike: ChatMessageUi.RatingUi? = null

    /** The models once loaded, kept for this screen's lifetime; null until then. */
    private var models: AssistantModels? = null

    private var modelsLoad: Job? = null

    override fun onIntent(intent: AssistantIntent) {
        when (intent) {
            // Capped as typed, so the API's length limit is never the reason a question fails.
            is AssistantIntent.QuestionChanged ->
                _state.update { it.copy(question = intent.value.take(AssistantQuestion.MAX_LENGTH)) }
            AssistantIntent.SendQuestion -> ask(_state.value.question)
            is AssistantIntent.SuggestionClicked -> ask(intent.question)
            is AssistantIntent.LikeAnswer -> like(intent.messageId)
            is AssistantIntent.DislikeAnswer -> dislike(intent.messageId)
            is AssistantIntent.ShareChatAnswered -> shareAnswered(intent.share)
            AssistantIntent.SettingsClicked -> openModelPicker()
            is AssistantIntent.ModelMenuExpandedChanged -> updatePicker {
                it.copy(isMenuExpanded = intent.expanded && it.showsOptions)
            }
            is AssistantIntent.ModelSelected -> updatePicker { picker ->
                if (picker.options.none { it.id == intent.modelId }) {
                    picker
                } else {
                    picker.copy(pendingId = intent.modelId, isMenuExpanded = false)
                }
            }
            AssistantIntent.ConfirmModel -> confirmModel()
            AssistantIntent.DismissDialog -> closeModelPicker()
            AssistantIntent.RetryModels -> loadModelsOnce()
            AssistantIntent.TermsClicked -> {
                closeModelPicker()
                viewModelScope.launch { _effect.send(AssistantEffect.OpenTerms) }
            }
        }
    }

    private fun updatePicker(transform: (ModelPickerState) -> ModelPickerState) {
        _state.update { it.copy(modelPicker = transform(it.modelPicker)) }
    }

    /** Closes the dialog without saving: the model picked but not confirmed is dropped. */
    private fun closeModelPicker() = updatePicker {
        it.copy(isOpen = false, isMenuExpanded = false, pendingId = it.selectedId)
    }

    /** Opens the dialog on the model in use; the models load the first time only. */
    private fun openModelPicker() {
        updatePicker { it.copy(isOpen = true, isMenuExpanded = false, pendingId = it.selectedId) }
        if (models == null) loadModelsOnce()
    }

    private fun loadModelsOnce() {
        if (modelsLoad?.isActive == true) return
        updatePicker { it.copy(isLoading = true, hasError = false) }
        modelsLoad = viewModelScope.launch {
            loadModels()
                .onSuccess { loaded ->
                    models = loaded
                    updatePicker {
                        it.copy(
                            isLoading = false,
                            options = loaded.toOptionsUi(),
                            selectedId = loaded.selectedId,
                            pendingId = loaded.selectedId,
                        )
                    }
                }
                // Questions keep going to the default (or the saved choice) meanwhile.
                .onFailure { updatePicker { it.copy(isLoading = false, hasError = true) } }
        }
    }

    /** Saves the picked model and closes the dialog; the next question goes to it. */
    private fun confirmModel() {
        val picker = _state.value.modelPicker
        val loaded = models ?: return
        val picked = picker.pendingId ?: return
        if (!picker.isConfirmEnabled) return
        updatePicker { it.copy(isOpen = false, isMenuExpanded = false) }
        if (picked == picker.selectedId) return
        viewModelScope.launch {
            saveModel(picked, loaded.defaultId)
                .onSuccess {
                    models = loaded.copy(selectedId = picked)
                    updatePicker { it.copy(selectedId = picked, pendingId = picked) }
                }
                .onFailure {
                    updatePicker { it.copy(pendingId = it.selectedId) }
                    _effect.send(AssistantEffect.ModelSaveFailed)
                }
        }
    }

    /**
     * The API doesn't know the saved model: the choice is already cleared, so the default is in use. The
     * cached list is out of date too, so the dialog loads it again next time it opens.
     */
    private fun fallBackToDefaultModel() {
        if (modelsLoad?.isActive == true) return
        models = null
        updatePicker { ModelPickerState(isOpen = it.isOpen) }
        if (_state.value.modelPicker.isOpen) loadModelsOnce()
    }

    private fun like(messageId: Long) {
        val answer = rateable[messageId] ?: return
        val previous = ratingOf(messageId)
        if (previous == ChatMessageUi.RatingUi.Liked || _state.value.showsSharePrompt) return
        setRating(messageId, ChatMessageUi.RatingUi.Liked)
        send(messageId, answer.id, AnswerRating.Like, sharedChat = null, previous = previous)
    }

    /** Shows the dislike at once and asks whether to share the chat; it's saved once the user answers. */
    private fun dislike(messageId: Long) {
        if (messageId !in rateable || _state.value.showsSharePrompt) return
        val previous = ratingOf(messageId)
        if (previous == ChatMessageUi.RatingUi.Disliked) return
        ratingBeforeDislike = previous
        setRating(messageId, ChatMessageUi.RatingUi.Disliked)
        _state.update { it.copy(sharePromptFor = messageId) }
    }

    private fun shareAnswered(share: Boolean) {
        val messageId = _state.value.sharePromptFor ?: return
        _state.update { it.copy(sharePromptFor = null) }
        val answer = rateable[messageId] ?: return
        val chat = if (share) SharedChat(answer.history, answer.question, answer.text) else null
        send(messageId, answer.id, AnswerRating.Dislike, chat, previous = ratingBeforeDislike)
        ratingBeforeDislike = null
    }

    private fun send(
        messageId: Long,
        answerId: String,
        rating: AnswerRating,
        sharedChat: SharedChat?,
        previous: ChatMessageUi.RatingUi?,
    ) {
        viewModelScope.launch {
            rateAnswer(answerId, rating, sharedChat).onFailure {
                // Back as it was, unless the user has rated it again since.
                if (ratingOf(messageId) == rating.toRatingUi()) setRating(messageId, previous)
                _effect.send(AssistantEffect.RateFailed)
            }
        }
    }

    private fun ratingOf(messageId: Long): ChatMessageUi.RatingUi? =
        _state.value.messages.firstOrNull { it.id == messageId }?.rating

    private fun setRating(messageId: Long, rating: ChatMessageUi.RatingUi?) {
        _state.update { state ->
            state.copy(messages = state.messages.map { if (it.id == messageId) it.copy(rating = rating) else it })
        }
    }

    private fun ask(text: String) {
        val question = text.trim()
        if (question.isEmpty() || question.length > AssistantQuestion.MAX_LENGTH || _state.value.isAsking) return

        val questionMessage = question.toQuestionMessage(nextMessageId++)
        _state.update { it.copy(messages = it.messages + questionMessage, question = "", isAsking = true) }

        viewModelScope.launch {
            val sentHistory = history.toList()
            askAssistant(question, sentHistory)
                .onSuccess { answer ->
                    history += AssistantTurn(question, answer.text)
                    val message = answer.toChatMessage(nextMessageId++)
                    answer.id?.let { rateable[message.id] = RateableAnswer(it, sentHistory, question, answer.text) }
                    _state.update { it.copy(messages = it.messages + message, isAsking = false) }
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
                    if (error is AssistantUnknownModelException) fallBackToDefaultModel()
                    // Never retried here: the user sends it again when they want to.
                    _effect.send(AssistantEffect.AskFailed(error.toAssistantError()))
                }
        }
    }
}

/**
 * What the user is told about a failed question. A rate limit with a wait over a minute is the daily
 * question limit; a duplicate request (it shouldn't happen) is a plain failure.
 */
private fun Throwable.toAssistantError(): AssistantError = when (this) {
    is AssistantBusyException -> AssistantError.Busy
    is AssistantTimeoutException -> AssistantError.TimedOut
    is AssistantRateLimitedException -> {
        val wait = retryAfter
        if (wait != null && wait > 1.minutes) AssistantError.DailyQuestionLimit else AssistantError.RateLimited
    }
    is AssistantBudgetExceededException -> AssistantError.BudgetExceeded
    is AssistantUnknownModelException -> AssistantError.UnknownModel
    else -> AssistantError.Failed
}

/** An answer's id, and the chat that led to it: the history sent with its question, the question and the answer. */
private data class RateableAnswer(
    val id: String,
    val history: List<AssistantTurn>,
    val question: String,
    val text: String,
)
