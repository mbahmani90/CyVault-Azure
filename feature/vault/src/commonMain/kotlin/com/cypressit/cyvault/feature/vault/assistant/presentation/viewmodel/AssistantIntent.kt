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

    /** The settings icon in the top bar: opens the model dialog, loading the models the first time. */
    data object SettingsClicked : AssistantIntent

    /** The model dropdown opened or closed. */
    data class ModelMenuExpandedChanged(val expanded: Boolean) : AssistantIntent

    /** A model picked in the dropdown; it's saved only on [ConfirmModel]. */
    data class ModelSelected(val modelId: String) : AssistantIntent

    /** The dialog's confirm button: the picked model applies from the next question on. */
    data object ConfirmModel : AssistantIntent

    /** The dialog's cancel button or a tap outside: nothing changes. */
    data object DismissDialog : AssistantIntent

    /** The dialog's retry after the models failed to load. */
    data object RetryModels : AssistantIntent

    /** The dialog's "Terms and risk notice" link: closes the dialog and opens the terms to read. */
    data object TermsClicked : AssistantIntent
}
