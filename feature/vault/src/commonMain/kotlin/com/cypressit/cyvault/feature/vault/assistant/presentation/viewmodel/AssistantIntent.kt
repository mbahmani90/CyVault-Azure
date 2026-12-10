package com.cypressit.cyvault.feature.vault.assistant.presentation.viewmodel

sealed interface AssistantIntent {
    data class QuestionChanged(val value: String) : AssistantIntent

    /** The send button or the keyboard's send action: asks the question typed. */
    data object SendQuestion : AssistantIntent

    /** A suggested question on the empty screen: asked as it is. */
    data class SuggestionClicked(val question: String) : AssistantIntent

    /** The like button under the answer with this message id. */
    data class LikeAnswer(val messageId: Long) : AssistantIntent

    /** The dislike button under the answer with this message id: asks whether to share the chat. */
    data class DislikeAnswer(val messageId: Long) : AssistantIntent

    /** The answer to "Share this chat?"; dismissing the dialog is a no. */
    data class ShareChatAnswered(val share: Boolean) : AssistantIntent
}
