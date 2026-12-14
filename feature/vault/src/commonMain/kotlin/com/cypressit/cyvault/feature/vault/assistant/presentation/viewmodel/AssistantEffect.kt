package com.cypressit.cyvault.feature.vault.assistant.presentation.viewmodel

sealed interface AssistantEffect {
    /** No answer this time; the question is back in the field so the user can send it again. */
    data class AskFailed(val reason: AssistantError) : AssistantEffect

    /** The like or dislike wasn't saved; the buttons are back as they were. */
    data object RateFailed : AssistantEffect

    /** The picked model wasn't saved; the one in use stays. */
    data object ModelSaveFailed : AssistantEffect

    /** Open the terms and risk notice to read. */
    data object OpenTerms : AssistantEffect
}

enum class AssistantError {
    Busy,
    TimedOut,
    Failed,

    /** Too many questions in a short time: try again in a minute. */
    RateLimited,

    /** Today's number of questions is used up: try again tomorrow. */
    DailyQuestionLimit,

    /** Today's assistant budget is used up: it resets at midnight UTC. */
    BudgetExceeded,

    /** The saved model isn't offered any more: the choice is cleared and the default is used. */
    UnknownModel,
}
