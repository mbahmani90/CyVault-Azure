package com.cypressit.cyvault.feature.vault.assistant.presentation.viewmodel

import com.cypressit.cyvault.feature.vault.assistant.domain.model.AssistantQuestion
import com.cypressit.cyvault.feature.vault.assistant.presentation.model.ChatMessageUi

data class AssistantState(
    /** The conversation so far, oldest first. It lives only on this screen, not on the server. */
    val messages: List<ChatMessageUi> = emptyList(),
    val question: String = "",
    /** True from sending a question until its answer or error comes back. */
    val isAsking: Boolean = false,
    /** The disliked answer whose "Share this chat?" dialog is open; null when none is. */
    val sharePromptFor: Long? = null,
) {
    val showsSharePrompt: Boolean
        get() = sharePromptFor != null

    val isSendEnabled: Boolean
        get() = question.isNotBlank() && question.trim().length <= AssistantQuestion.MAX_LENGTH && !isAsking

    /** No conversation yet: the screen shows suggested questions instead. */
    val showsSuggestions: Boolean
        get() = messages.isEmpty() && !isAsking
}
