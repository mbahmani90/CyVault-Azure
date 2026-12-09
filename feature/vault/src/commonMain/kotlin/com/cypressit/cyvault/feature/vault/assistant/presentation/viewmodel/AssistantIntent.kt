package com.cypressit.cyvault.feature.vault.assistant.presentation.viewmodel

sealed interface AssistantIntent {
    data class QuestionChanged(val value: String) : AssistantIntent

    /** The send button or the keyboard's send action: asks the question typed. */
    data object SendQuestion : AssistantIntent

    /** A suggested question on the empty screen: asked as it is. */
    data class SuggestionClicked(val question: String) : AssistantIntent
}
