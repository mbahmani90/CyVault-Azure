package com.cypressit.cyvault.feature.vault.assistant.presentation.viewmodel

sealed interface AssistantEffect {
    /** No answer this time; the question is back in the field so the user can send it again. */
    data class AskFailed(val reason: AssistantError) : AssistantEffect
}

enum class AssistantError { Busy, TimedOut, Failed }
