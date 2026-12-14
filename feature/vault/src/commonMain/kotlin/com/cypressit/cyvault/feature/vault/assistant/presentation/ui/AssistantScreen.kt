package com.cypressit.cyvault.feature.vault.assistant.presentation.ui

import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.WindowInsets
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.ime
import androidx.compose.foundation.layout.navigationBars
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.union
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.layout.windowInsetsPadding
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.lazy.rememberLazyListState
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.KeyboardActions
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.filled.Send
import androidx.compose.material.icons.filled.AutoAwesome
import androidx.compose.material.icons.filled.Settings
import androidx.compose.material.icons.filled.ThumbDown
import androidx.compose.material.icons.filled.ThumbUp
import androidx.compose.material.icons.outlined.ThumbDown
import androidx.compose.material.icons.outlined.ThumbUp
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.DropdownMenuItem
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.ExposedDropdownMenuAnchorType
import androidx.compose.material3.ExposedDropdownMenuBox
import androidx.compose.material3.ExposedDropdownMenuDefaults
import androidx.compose.material3.FilledIconButton
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.LinearProgressIndicator
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Scaffold
import androidx.compose.material3.SnackbarHost
import androidx.compose.material3.SnackbarHostState
import androidx.compose.material3.SuggestionChip
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.material3.TextField
import androidx.compose.material3.TextFieldDefaults
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.remember
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.text.AnnotatedString
import androidx.compose.ui.text.SpanStyle
import androidx.compose.ui.text.buildAnnotatedString
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.unit.dp
import com.cypressit.cyvault.feature.vault.assistant.presentation.model.ChatMessageUi
import com.cypressit.cyvault.feature.vault.assistant.presentation.viewmodel.AssistantEffect
import com.cypressit.cyvault.feature.vault.assistant.presentation.viewmodel.AssistantError
import com.cypressit.cyvault.feature.vault.assistant.presentation.viewmodel.AssistantIntent
import com.cypressit.cyvault.feature.vault.assistant.presentation.viewmodel.AssistantState
import com.cypressit.cyvault.feature.vault.assistant.presentation.viewmodel.AssistantViewModel
import com.cypressit.cyvault.feature.vault.assistant.presentation.viewmodel.ModelPickerState
import com.cypressit.cyvault.systemdesign.components.CyTopAppBar
import com.cypressit.cyvault.testtags.AssistantTags
import cyvault.vault.generated.resources.Res
import cyvault.vault.generated.resources.assistant_answer_usage
import cyvault.vault.generated.resources.assistant_dislike_description
import cyvault.vault.generated.resources.assistant_error_budget_exceeded
import cyvault.vault.generated.resources.assistant_error_busy
import cyvault.vault.generated.resources.assistant_error_daily_question_limit
import cyvault.vault.generated.resources.assistant_error_failed
import cyvault.vault.generated.resources.assistant_error_model_save_failed
import cyvault.vault.generated.resources.assistant_error_rate_failed
import cyvault.vault.generated.resources.assistant_error_rate_limited
import cyvault.vault.generated.resources.assistant_error_timed_out
import cyvault.vault.generated.resources.assistant_error_unknown_model
import cyvault.vault.generated.resources.assistant_intro_message
import cyvault.vault.generated.resources.assistant_intro_title
import cyvault.vault.generated.resources.assistant_like_description
import cyvault.vault.generated.resources.assistant_model_cancel
import cyvault.vault.generated.resources.assistant_model_confirm
import cyvault.vault.generated.resources.assistant_model_current
import cyvault.vault.generated.resources.assistant_model_dialog_title
import cyvault.vault.generated.resources.assistant_model_field_label
import cyvault.vault.generated.resources.assistant_model_load_failed
import cyvault.vault.generated.resources.assistant_model_loading
import cyvault.vault.generated.resources.assistant_model_retry
import cyvault.vault.generated.resources.assistant_question_placeholder
import cyvault.vault.generated.resources.assistant_send_description
import cyvault.vault.generated.resources.assistant_settings_description
import cyvault.vault.generated.resources.assistant_share_confirm
import cyvault.vault.generated.resources.assistant_share_decline
import cyvault.vault.generated.resources.assistant_share_message
import cyvault.vault.generated.resources.assistant_share_title
import cyvault.vault.generated.resources.assistant_suggestion_car
import cyvault.vault.generated.resources.assistant_suggestion_fruit
import cyvault.vault.generated.resources.assistant_suggestion_income
import cyvault.vault.generated.resources.assistant_terms
import cyvault.vault.generated.resources.assistant_thinking
import cyvault.vault.generated.resources.assistant_title
import org.jetbrains.compose.resources.StringResource
import org.jetbrains.compose.resources.getString
import org.jetbrains.compose.resources.stringResource
import org.koin.compose.viewmodel.koinViewModel

private val Suggestions: List<StringResource> = listOf(
    Res.string.assistant_suggestion_fruit,
    Res.string.assistant_suggestion_car,
    Res.string.assistant_suggestion_income,
)

/** The only composable that knows the ViewModel: it collects state and effects for the screen. */
@Composable
internal fun AssistantRoute(
    onNavigateBack: () -> Unit,
    onOpenTerms: () -> Unit,
    viewModel: AssistantViewModel = koinViewModel(),
) {
    val state by viewModel.state.collectAsState()
    val snackbarHostState = remember { SnackbarHostState() }

    LaunchedEffect(Unit) {
        viewModel.effect.collect { effect ->
            when (effect) {
                is AssistantEffect.AskFailed -> snackbarHostState.showSnackbar(
                    getString(
                        when (effect.reason) {
                            AssistantError.Busy -> Res.string.assistant_error_busy
                            AssistantError.TimedOut -> Res.string.assistant_error_timed_out
                            AssistantError.Failed -> Res.string.assistant_error_failed
                            AssistantError.RateLimited -> Res.string.assistant_error_rate_limited
                            AssistantError.DailyQuestionLimit -> Res.string.assistant_error_daily_question_limit
                            AssistantError.BudgetExceeded -> Res.string.assistant_error_budget_exceeded
                            AssistantError.UnknownModel -> Res.string.assistant_error_unknown_model
                        },
                    ),
                )
                AssistantEffect.RateFailed -> snackbarHostState.showSnackbar(
                    getString(Res.string.assistant_error_rate_failed),
                )
                AssistantEffect.ModelSaveFailed -> snackbarHostState.showSnackbar(
                    getString(Res.string.assistant_error_model_save_failed),
                )
                AssistantEffect.OpenTerms -> onOpenTerms()
            }
        }
    }

    AssistantScreen(
        state = state,
        onIntent = viewModel::onIntent,
        snackbarHostState = snackbarHostState,
        onNavigateBack = onNavigateBack,
    )
}

/** Stateless: renders [state] and reports every user action as an [AssistantIntent]. */
@Composable
internal fun AssistantScreen(
    state: AssistantState,
    onIntent: (AssistantIntent) -> Unit,
    snackbarHostState: SnackbarHostState,
    onNavigateBack: () -> Unit,
) {
    Scaffold(
        topBar = {
            CyTopAppBar(
                title = stringResource(Res.string.assistant_title),
                onNavigateBack = onNavigateBack,
                actions = {
                    IconButton(
                        onClick = { onIntent(AssistantIntent.SettingsClicked) },
                        modifier = Modifier.testTag(AssistantTags.SETTINGS_BUTTON),
                    ) {
                        Icon(
                            imageVector = Icons.Default.Settings,
                            contentDescription = stringResource(Res.string.assistant_settings_description),
                        )
                    }
                },
            )
        },
        bottomBar = {
            QuestionBar(
                question = state.question,
                isSendEnabled = state.isSendEnabled,
                onQuestionChange = { onIntent(AssistantIntent.QuestionChanged(it)) },
                onSend = { onIntent(AssistantIntent.SendQuestion) },
            )
        },
        snackbarHost = { SnackbarHost(snackbarHostState) },
        // The top bar and the question bar handle the system bars themselves.
        contentWindowInsets = WindowInsets(0),
    ) { paddingValues ->
        if (state.showsSuggestions) {
            Intro(
                onSuggestionClick = { onIntent(AssistantIntent.SuggestionClicked(it)) },
                modifier = Modifier.padding(paddingValues),
            )
        } else {
            Conversation(
                messages = state.messages,
                isAsking = state.isAsking,
                onIntent = onIntent,
                modifier = Modifier.padding(paddingValues),
            )
        }
    }

    if (state.showsSharePrompt) {
        SharePrompt(onAnswer = { onIntent(AssistantIntent.ShareChatAnswered(it)) })
    }

    if (state.modelPicker.isOpen) {
        ModelDialog(picker = state.modelPicker, onIntent = onIntent)
    }
}

/** The settings dialog: pick the chat model for the next questions. Cancel or a tap outside changes nothing. */
@Composable
private fun ModelDialog(picker: ModelPickerState, onIntent: (AssistantIntent) -> Unit) {
    AlertDialog(
        onDismissRequest = { onIntent(AssistantIntent.DismissDialog) },
        title = { Text(stringResource(Res.string.assistant_model_dialog_title)) },
        text = {
            Column {
                ModelPickerContent(picker = picker, onIntent = onIntent)
                TextButton(
                    onClick = { onIntent(AssistantIntent.TermsClicked) },
                    modifier = Modifier.padding(top = 8.dp).testTag(AssistantTags.TERMS_BUTTON),
                ) {
                    Text(stringResource(Res.string.assistant_terms))
                }
            }
        },
        confirmButton = {
            TextButton(
                onClick = { onIntent(AssistantIntent.ConfirmModel) },
                enabled = picker.isConfirmEnabled,
                modifier = Modifier.testTag(AssistantTags.MODEL_CONFIRM),
            ) {
                Text(stringResource(Res.string.assistant_model_confirm))
            }
        },
        dismissButton = {
            TextButton(
                onClick = { onIntent(AssistantIntent.DismissDialog) },
                modifier = Modifier.testTag(AssistantTags.MODEL_CANCEL),
            ) {
                Text(stringResource(Res.string.assistant_model_cancel))
            }
        },
        modifier = Modifier.testTag(AssistantTags.MODEL_DIALOG),
    )
}

/** The dialog's model part: loading, the error with a retry, or the dropdown. */
@Composable
private fun ModelPickerContent(picker: ModelPickerState, onIntent: (AssistantIntent) -> Unit) {
    when {
        picker.isLoading -> Column(modifier = Modifier.testTag(AssistantTags.MODEL_LOADING)) {
            Text(
                text = stringResource(Res.string.assistant_model_loading),
                style = MaterialTheme.typography.bodyMedium,
            )
            LinearProgressIndicator(modifier = Modifier.fillMaxWidth())
        }
        picker.hasError -> Column {
            Text(
                text = stringResource(Res.string.assistant_model_load_failed),
                style = MaterialTheme.typography.bodyMedium,
                color = MaterialTheme.colorScheme.error,
                modifier = Modifier.testTag(AssistantTags.MODEL_ERROR),
            )
            TextButton(
                onClick = { onIntent(AssistantIntent.RetryModels) },
                modifier = Modifier.testTag(AssistantTags.MODEL_RETRY),
            ) {
                Text(stringResource(Res.string.assistant_model_retry))
            }
        }
        else -> ModelDropdown(picker = picker, onIntent = onIntent)
    }
}

/** The models by label, showing the one picked; the model in use is named small under it. */
@OptIn(ExperimentalMaterial3Api::class) // ExposedDropdownMenuBox
@Composable
private fun ModelDropdown(picker: ModelPickerState, onIntent: (AssistantIntent) -> Unit) {
    ExposedDropdownMenuBox(
        expanded = picker.isMenuExpanded,
        onExpandedChange = { onIntent(AssistantIntent.ModelMenuExpandedChanged(it)) },
    ) {
        OutlinedTextField(
            value = picker.pendingLabel,
            onValueChange = {},
            readOnly = true,
            singleLine = true,
            label = { Text(stringResource(Res.string.assistant_model_field_label)) },
            supportingText = picker.selectedLabel?.let { label ->
                { Text(stringResource(Res.string.assistant_model_current, label)) }
            },
            trailingIcon = { ExposedDropdownMenuDefaults.TrailingIcon(expanded = picker.isMenuExpanded) },
            modifier = Modifier
                .menuAnchor(ExposedDropdownMenuAnchorType.PrimaryNotEditable)
                .fillMaxWidth()
                .testTag(AssistantTags.MODEL_FIELD),
        )
        ExposedDropdownMenu(
            expanded = picker.isMenuExpanded,
            onDismissRequest = { onIntent(AssistantIntent.ModelMenuExpandedChanged(false)) },
        ) {
            picker.options.forEach { option ->
                DropdownMenuItem(
                    text = { Text(option.label) },
                    onClick = { onIntent(AssistantIntent.ModelSelected(option.id)) },
                    modifier = Modifier.testTag(AssistantTags.MODEL_OPTION),
                )
            }
        }
    }
}

/** After a dislike: asks whether to share the chat. Dismissing it is a no. */
@Composable
private fun SharePrompt(onAnswer: (Boolean) -> Unit) {
    AlertDialog(
        onDismissRequest = { onAnswer(false) },
        title = { Text(stringResource(Res.string.assistant_share_title)) },
        text = { Text(stringResource(Res.string.assistant_share_message)) },
        confirmButton = {
            TextButton(onClick = { onAnswer(true) }, modifier = Modifier.testTag(AssistantTags.SHARE_CONFIRM)) {
                Text(stringResource(Res.string.assistant_share_confirm))
            }
        },
        dismissButton = {
            TextButton(onClick = { onAnswer(false) }, modifier = Modifier.testTag(AssistantTags.SHARE_DECLINE)) {
                Text(stringResource(Res.string.assistant_share_decline))
            }
        },
        modifier = Modifier.testTag(AssistantTags.SHARE_DIALOG),
    )
}

/** The empty screen: what the assistant does, and a few questions to start with. */
@Composable
private fun Intro(
    onSuggestionClick: (String) -> Unit,
    modifier: Modifier = Modifier,
) {
    Column(
        modifier = modifier.fillMaxSize().padding(horizontal = 32.dp),
        verticalArrangement = Arrangement.Center,
        horizontalAlignment = Alignment.CenterHorizontally,
    ) {
        Box(
            modifier = Modifier
                .size(72.dp)
                .background(MaterialTheme.colorScheme.primaryContainer, CircleShape),
            contentAlignment = Alignment.Center,
        ) {
            Icon(
                imageVector = Icons.Default.AutoAwesome,
                contentDescription = null,
                tint = MaterialTheme.colorScheme.onPrimaryContainer,
                modifier = Modifier.size(36.dp),
            )
        }
        Spacer(Modifier.height(16.dp))
        Text(
            text = stringResource(Res.string.assistant_intro_title),
            style = MaterialTheme.typography.titleLarge,
            textAlign = TextAlign.Center,
        )
        Spacer(Modifier.height(8.dp))
        Text(
            text = stringResource(Res.string.assistant_intro_message),
            style = MaterialTheme.typography.bodyMedium,
            color = MaterialTheme.colorScheme.onSurfaceVariant,
            textAlign = TextAlign.Center,
        )
        Spacer(Modifier.height(24.dp))
        Suggestions.forEach { suggestion ->
            val text = stringResource(suggestion)
            SuggestionChip(
                onClick = { onSuggestionClick(text) },
                label = { Text(text) },
                shape = CircleShape,
                modifier = Modifier.testTag(AssistantTags.SUGGESTION),
            )
        }
    }
}

/** The questions and answers so far, newest at the bottom, with a bubble while one is pending. */
@Composable
private fun Conversation(
    messages: List<ChatMessageUi>,
    isAsking: Boolean,
    onIntent: (AssistantIntent) -> Unit,
    modifier: Modifier = Modifier,
) {
    val listState = rememberLazyListState()
    val itemCount = messages.size + if (isAsking) 1 else 0

    // Each new question, answer or pending bubble scrolls into view.
    LaunchedEffect(itemCount) {
        if (itemCount > 0) listState.animateScrollToItem(itemCount - 1)
    }

    LazyColumn(
        state = listState,
        modifier = modifier.fillMaxSize().testTag(AssistantTags.MESSAGE_LIST),
        contentPadding = PaddingValues(horizontal = 16.dp, vertical = 12.dp),
        verticalArrangement = Arrangement.spacedBy(8.dp),
    ) {
        items(messages, key = { it.id }) { message ->
            when (message.author) {
                ChatMessageUi.Author.User -> QuestionBubble(message.text)
                ChatMessageUi.Author.Assistant -> Column {
                    AnswerBubble {
                        Column {
                            Text(answerText(message))
                            message.usage?.let { usage -> UsageLine(usage) }
                        }
                    }
                    if (message.canRate) {
                        RatingButtons(
                            rating = message.rating,
                            onLike = { onIntent(AssistantIntent.LikeAnswer(message.id)) },
                            onDislike = { onIntent(AssistantIntent.DislikeAnswer(message.id)) },
                        )
                    }
                }
            }
        }
        if (isAsking) {
            item(key = "thinking") {
                AnswerBubble(modifier = Modifier.testTag(AssistantTags.THINKING)) {
                    Row(verticalAlignment = Alignment.CenterVertically) {
                        CircularProgressIndicator(modifier = Modifier.size(16.dp), strokeWidth = 2.dp)
                        Spacer(Modifier.size(8.dp))
                        Text(
                            text = stringResource(Res.string.assistant_thinking),
                            color = MaterialTheme.colorScheme.onSurfaceVariant,
                        )
                    }
                }
            }
        }
    }
}

/** The answer with its bold parts in bold. */
private fun answerText(message: ChatMessageUi): AnnotatedString = buildAnnotatedString {
    append(message.text)
    message.bold.forEach { range ->
        addStyle(SpanStyle(fontWeight = FontWeight.Bold), range.first, range.last + 1)
    }
}

/** Under an answer bubble: like and dislike, the chosen one filled and in the brand color. */
@Composable
private fun RatingButtons(
    rating: ChatMessageUi.RatingUi?,
    onLike: () -> Unit,
    onDislike: () -> Unit,
) {
    val liked = rating == ChatMessageUi.RatingUi.Liked
    val disliked = rating == ChatMessageUi.RatingUi.Disliked
    // Lined up with the bubble, past the assistant's 28dp avatar and its 8dp gap.
    Row(modifier = Modifier.padding(start = 36.dp)) {
        IconButton(onClick = onLike, modifier = Modifier.size(36.dp).testTag(AssistantTags.LIKE_BUTTON)) {
            Icon(
                imageVector = if (liked) Icons.Filled.ThumbUp else Icons.Outlined.ThumbUp,
                contentDescription = stringResource(Res.string.assistant_like_description),
                tint = if (liked) MaterialTheme.colorScheme.primary else MaterialTheme.colorScheme.onSurfaceVariant,
                modifier = Modifier.size(18.dp),
            )
        }
        IconButton(onClick = onDislike, modifier = Modifier.size(36.dp).testTag(AssistantTags.DISLIKE_BUTTON)) {
            Icon(
                imageVector = if (disliked) Icons.Filled.ThumbDown else Icons.Outlined.ThumbDown,
                contentDescription = stringResource(Res.string.assistant_dislike_description),
                tint = if (disliked) MaterialTheme.colorScheme.primary else MaterialTheme.colorScheme.onSurfaceVariant,
                modifier = Modifier.size(18.dp),
            )
        }
    }
}

/** Under an answer: the tokens it used and what they cost. */
@Composable
private fun UsageLine(usage: ChatMessageUi.UsageUi) {
    Text(
        text = stringResource(Res.string.assistant_answer_usage, usage.tokens, usage.cost),
        style = MaterialTheme.typography.labelSmall,
        color = MaterialTheme.colorScheme.onSurfaceVariant,
        modifier = Modifier.padding(top = 6.dp).testTag(AssistantTags.ANSWER_USAGE),
    )
}

/** The user's question: on the right, in the brand color. */
@Composable
private fun QuestionBubble(text: String) {
    Box(modifier = Modifier.fillMaxWidth(), contentAlignment = Alignment.CenterEnd) {
        Surface(
            shape = RoundedCornerShape(topStart = 20.dp, topEnd = 20.dp, bottomStart = 20.dp, bottomEnd = 4.dp),
            color = MaterialTheme.colorScheme.primary,
            contentColor = MaterialTheme.colorScheme.onPrimary,
            modifier = Modifier.widthIn(max = 300.dp).testTag(AssistantTags.QUESTION_MESSAGE),
        ) {
            Text(text = text, modifier = Modifier.padding(horizontal = 16.dp, vertical = 10.dp))
        }
    }
}

/** The assistant's side: a small sparkle and a neutral bubble on the left. */
@Composable
private fun AnswerBubble(
    modifier: Modifier = Modifier,
    content: @Composable () -> Unit,
) {
    Row(verticalAlignment = Alignment.Top, modifier = Modifier.fillMaxWidth()) {
        Box(
            modifier = Modifier
                .size(28.dp)
                .background(MaterialTheme.colorScheme.primaryContainer, CircleShape),
            contentAlignment = Alignment.Center,
        ) {
            Icon(
                imageVector = Icons.Default.AutoAwesome,
                contentDescription = null,
                tint = MaterialTheme.colorScheme.onPrimaryContainer,
                modifier = Modifier.size(16.dp),
            )
        }
        Spacer(Modifier.size(8.dp))
        Surface(
            shape = RoundedCornerShape(topStart = 4.dp, topEnd = 20.dp, bottomStart = 20.dp, bottomEnd = 20.dp),
            color = MaterialTheme.colorScheme.surfaceContainerHigh,
            contentColor = MaterialTheme.colorScheme.onSurface,
            modifier = modifier.widthIn(max = 300.dp).testTag(AssistantTags.ANSWER_MESSAGE),
        ) {
            Box(modifier = Modifier.padding(horizontal = 16.dp, vertical = 10.dp)) { content() }
        }
    }
}

/**
 * The question field and send button. It sits above the system navigation bar, or above the
 * keyboard while it's open.
 */
@Composable
private fun QuestionBar(
    question: String,
    isSendEnabled: Boolean,
    onQuestionChange: (String) -> Unit,
    onSend: () -> Unit,
) {
    Row(
        modifier = Modifier
            .fillMaxWidth()
            .windowInsetsPadding(WindowInsets.ime.union(WindowInsets.navigationBars))
            .padding(horizontal = 16.dp, vertical = 8.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        TextField(
            value = question,
            onValueChange = onQuestionChange,
            placeholder = { Text(stringResource(Res.string.assistant_question_placeholder)) },
            shape = RoundedCornerShape(28.dp),
            maxLines = 4,
            keyboardOptions = KeyboardOptions(imeAction = ImeAction.Send),
            keyboardActions = KeyboardActions(onSend = { if (isSendEnabled) onSend() }),
            colors = TextFieldDefaults.colors(
                focusedContainerColor = MaterialTheme.colorScheme.surfaceContainerHigh,
                unfocusedContainerColor = MaterialTheme.colorScheme.surfaceContainerHigh,
                focusedIndicatorColor = Color.Transparent,
                unfocusedIndicatorColor = Color.Transparent,
            ),
            modifier = Modifier.weight(1f).testTag(AssistantTags.QUESTION_FIELD),
        )
        Spacer(Modifier.size(8.dp))
        FilledIconButton(
            onClick = onSend,
            enabled = isSendEnabled,
            modifier = Modifier.size(48.dp).testTag(AssistantTags.SEND_BUTTON),
        ) {
            Icon(
                imageVector = Icons.AutoMirrored.Filled.Send,
                contentDescription = stringResource(Res.string.assistant_send_description),
            )
        }
    }
}
