package com.cypressit.cyvault.feature.vault.assistant.presentation.model

/** One bubble in the conversation on screen: the user's question or the assistant's answer. */
data class ChatMessageUi(
    /** Unique on this screen; the list's key. */
    val id: Long,
    val author: Author,
    val text: String,
) {
    enum class Author { User, Assistant }
}
