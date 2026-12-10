package com.cypressit.cyvault.feature.vault.assistant.presentation.model

/** One bubble in the conversation on screen: the user's question or the assistant's answer. */
data class ChatMessageUi(
    /** Unique on this screen; the list's key. */
    val id: Long,
    val author: Author,
    /** Plain text: an answer's Markdown marks are already removed. */
    val text: String,
    /** Parts of [text] to show in bold. */
    val bold: List<IntRange> = emptyList(),
    /** Under an answer: its tokens and cost. Null for questions, and for answers without usage. */
    val usage: UsageUi? = null,
    /** True for an answer the API kept an id for: it shows the like and dislike buttons. */
    val canRate: Boolean = false,
    /** The user's verdict on this answer, if any. */
    val rating: RatingUi? = null,
) {
    enum class Author { User, Assistant }

    enum class RatingUi { Liked, Disliked }

    /** Ready to show: [tokens] such as "1,240" and [cost] such as "$0.0011". */
    data class UsageUi(val tokens: String, val cost: String)
}
