package com.cypressit.cyvault.feature.vault.assistant.presentation.ui

import androidx.compose.material3.SnackbarHostState
import androidx.compose.ui.test.ComposeUiTest
import androidx.compose.ui.test.ExperimentalTestApi
import androidx.compose.ui.test.assertIsDisplayed
import androidx.compose.ui.test.assertIsNotEnabled
import androidx.compose.ui.test.assertTextContains
import androidx.compose.ui.test.onAllNodesWithTag
import androidx.compose.ui.test.onNodeWithTag
import androidx.compose.ui.test.onNodeWithText
import androidx.compose.ui.test.performClick
import androidx.compose.ui.test.v2.runComposeUiTest
import com.cypressit.cyvault.feature.vault.assistant.presentation.model.ModelOptionUi
import com.cypressit.cyvault.feature.vault.assistant.presentation.viewmodel.AssistantIntent
import com.cypressit.cyvault.feature.vault.assistant.presentation.viewmodel.AssistantState
import com.cypressit.cyvault.feature.vault.assistant.presentation.viewmodel.ModelPickerState
import com.cypressit.cyvault.systemdesign.theme.CyTheme
import com.cypressit.cyvault.testtags.AssistantTags
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import kotlin.test.assertEquals

/** The stateless model dialog: what each of its states shows, and the intent each tap sends. */
@OptIn(ExperimentalTestApi::class) // runComposeUiTest
@RunWith(RobolectricTestRunner::class)
class AssistantModelDialogTest {

    private val intents = mutableListOf<AssistantIntent>()

    private val options = listOf(ModelOptionUi("gpt-5.4-mini", "GPT-5.4 mini"), ModelOptionUi("gpt-5.4", "GPT-5.4"))

    private val loaded = ModelPickerState(
        isOpen = true,
        options = options,
        selectedId = "gpt-5.4-mini",
        pendingId = "gpt-5.4",
    )

    private fun ComposeUiTest.show(picker: ModelPickerState) = setContent {
        CyTheme(darkTheme = false) {
            AssistantScreen(
                state = AssistantState(modelPicker = picker),
                onIntent = { intents += it },
                snackbarHostState = SnackbarHostState(),
                onNavigateBack = {},
            )
        }
    }

    @Test
    fun settingsIcon_sendsSettingsClicked() = runComposeUiTest {
        show(ModelPickerState())

        onNodeWithTag(AssistantTags.MODEL_DIALOG).assertDoesNotExist()
        onNodeWithTag(AssistantTags.SETTINGS_BUTTON).performClick()

        assertEquals(listOf<AssistantIntent>(AssistantIntent.SettingsClicked), intents)
    }

    @Test
    fun loading_showsTheLoadingStateAndNoConfirm() = runComposeUiTest {
        show(ModelPickerState(isOpen = true, isLoading = true))

        onNodeWithText("Assistant model").assertIsDisplayed()
        onNodeWithTag(AssistantTags.MODEL_LOADING).assertIsDisplayed()
        onNodeWithTag(AssistantTags.MODEL_CONFIRM).assertIsNotEnabled()
    }

    @Test
    fun error_showsTheMessageAndRetries() = runComposeUiTest {
        show(ModelPickerState(isOpen = true, hasError = true))

        onNodeWithText("Couldn't load the models. The assistant uses the default.").assertIsDisplayed()
        onNodeWithTag(AssistantTags.MODEL_RETRY).performClick()

        assertEquals(listOf<AssistantIntent>(AssistantIntent.RetryModels), intents)
    }

    @Test
    fun loaded_showsThePickedModelAndTheOneInUse() = runComposeUiTest {
        show(loaded)

        onNodeWithTag(AssistantTags.MODEL_FIELD).assertTextContains("GPT-5.4")
        onNodeWithText("In use: GPT-5.4 mini").assertIsDisplayed()
    }

    @Test
    fun field_opensTheMenu() = runComposeUiTest {
        show(loaded)

        onNodeWithTag(AssistantTags.MODEL_FIELD).performClick()

        assertEquals(listOf<AssistantIntent>(AssistantIntent.ModelMenuExpandedChanged(true)), intents)
    }

    @Test
    fun expandedMenu_listsTheLabels_andPickingOneSendsIt() = runComposeUiTest {
        show(loaded.copy(isMenuExpanded = true))

        assertEquals(
            2,
            onAllNodesWithTag(AssistantTags.MODEL_OPTION, useUnmergedTree = true).fetchSemanticsNodes().size,
        )
        onNodeWithText("GPT-5.4 mini").assertIsDisplayed()
        onAllNodesWithTag(AssistantTags.MODEL_OPTION, useUnmergedTree = true)[0].performClick()

        assertEquals(listOf<AssistantIntent>(AssistantIntent.ModelSelected("gpt-5.4-mini")), intents)
    }

    @Test
    fun confirmAndCancel_sendTheirIntents() = runComposeUiTest {
        show(loaded)

        onNodeWithTag(AssistantTags.MODEL_CONFIRM).performClick()
        onNodeWithTag(AssistantTags.MODEL_CANCEL).performClick()

        assertEquals(listOf(AssistantIntent.ConfirmModel, AssistantIntent.DismissDialog), intents)
    }

    @Test
    fun termsLink_sendsTermsClicked() = runComposeUiTest {
        show(loaded)

        onNodeWithText("Terms and risk notice").assertIsDisplayed()
        onNodeWithTag(AssistantTags.TERMS_BUTTON).performClick()

        assertEquals(listOf<AssistantIntent>(AssistantIntent.TermsClicked), intents)
    }
}
