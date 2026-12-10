package com.cypressit.cyvault.feature.vault.assistant.presentation.model

/** An answer without its Markdown marks, and the parts of it that were bold. */
data class StyledAnswer(val text: String, val bold: List<IntRange>)
