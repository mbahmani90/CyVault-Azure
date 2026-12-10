package com.cypressit.cyvault.feature.vault.assistant.presentation.mapper

import com.cypressit.cyvault.feature.vault.assistant.domain.model.AnswerRating
import com.cypressit.cyvault.feature.vault.assistant.domain.model.AssistantAnswer
import com.cypressit.cyvault.feature.vault.assistant.domain.model.AssistantUsage
import com.cypressit.cyvault.feature.vault.assistant.presentation.model.ChatMessageUi
import com.cypressit.cyvault.feature.vault.home.presentation.ui.currencySymbol
import kotlin.math.abs
import kotlin.math.round

fun AssistantAnswer.toChatMessage(id: Long): ChatMessageUi {
    val styled = parseAnswerMarkdown(text)
    return ChatMessageUi(
        id = id,
        author = ChatMessageUi.Author.Assistant,
        text = styled.text,
        bold = styled.bold,
        usage = usage?.toUsageUi(),
        canRate = this.id != null,
    )
}

/** The user's question as it shows in the conversation. */
fun String.toQuestionMessage(id: Long): ChatMessageUi =
    ChatMessageUi(id = id, author = ChatMessageUi.Author.User, text = this)

fun AssistantUsage.toUsageUi(): ChatMessageUi.UsageUi =
    ChatMessageUi.UsageUi(tokens = totalTokens.grouped(), cost = "${currencySymbol(currency)}${cost.fmt4dp()}")

/** 1240 as "1,240". */
private fun Int.grouped(): String =
    abs(this).toString().reversed().chunked(3).joinToString(",").reversed().let { if (this < 0) "-$it" else it }

/** An answer costs fractions of a cent, so four decimals: 0.00109 as "0.0011". */
private fun Double.fmt4dp(): String {
    val scaled = round(this * 10_000).toLong()
    return "${scaled / 10_000}.${(abs(scaled % 10_000)).toString().padStart(4, '0')}"
}

fun AnswerRating.toRatingUi(): ChatMessageUi.RatingUi = when (this) {
    AnswerRating.Like -> ChatMessageUi.RatingUi.Liked
    AnswerRating.Dislike -> ChatMessageUi.RatingUi.Disliked
}
