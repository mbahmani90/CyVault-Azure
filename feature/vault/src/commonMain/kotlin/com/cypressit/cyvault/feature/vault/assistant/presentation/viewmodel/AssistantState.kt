package com.cypressit.cyvault.feature.vault.assistant.presentation.viewmodel

import com.cypressit.cyvault.feature.vault.assistant.domain.model.AssistantQuestion
import com.cypressit.cyvault.feature.vault.assistant.presentation.model.ChatMessageUi
import com.cypressit.cyvault.feature.vault.assistant.presentation.model.ModelOptionUi

data class AssistantState(
    /** The conversation so far, oldest first. It lives only on this screen, not on the server. */
    val messages: List<ChatMessageUi> = emptyList(),
    val question: String = "",
    /** True from sending a question until its answer or error comes back. */
    val isAsking: Boolean = false,
    /** The disliked answer whose "Share this chat?" dialog is open; null when none is. */
    val sharePromptFor: Long? = null,
    /** The settings dialog where the user picks the chat model. */
    val modelPicker: ModelPickerState = ModelPickerState(),
) {
    val showsSharePrompt: Boolean
        get() = sharePromptFor != null

    val isSendEnabled: Boolean
        get() = question.isNotBlank() && question.trim().length <= AssistantQuestion.MAX_LENGTH && !isAsking

    /** No conversation yet: the screen shows suggested questions instead. */
    val showsSuggestions: Boolean
        get() = messages.isEmpty() && !isAsking
}

/** The model dialog: the models once loaded, the one in use and the one picked but not yet confirmed. */
data class ModelPickerState(
    val isOpen: Boolean = false,
    /** True while the models are loading. */
    val isLoading: Boolean = false,
    /** The models couldn't be loaded: the dialog offers a retry, and questions go to the default. */
    val hasError: Boolean = false,
    /** The models the user may pick; empty until loaded. */
    val options: List<ModelOptionUi> = emptyList(),
    /** The model questions go to; null until the models are loaded. */
    val selectedId: String? = null,
    /** The model picked in the dropdown, saved only on confirm. */
    val pendingId: String? = null,
    val isMenuExpanded: Boolean = false,
) {
    /** The dropdown's text: the picked model's label. */
    val pendingLabel: String
        get() = options.firstOrNull { it.id == pendingId }?.label.orEmpty()

    /** The label of the model in use, shown small in the dialog; null until the models are loaded. */
    val selectedLabel: String?
        get() = options.firstOrNull { it.id == selectedId }?.label

    val showsOptions: Boolean
        get() = !isLoading && !hasError && options.isNotEmpty()

    val isConfirmEnabled: Boolean
        get() = showsOptions && pendingId != null
}
