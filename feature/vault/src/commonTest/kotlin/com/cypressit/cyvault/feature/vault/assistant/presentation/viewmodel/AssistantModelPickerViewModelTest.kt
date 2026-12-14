package com.cypressit.cyvault.feature.vault.assistant.presentation.viewmodel

import com.cypressit.cyvault.feature.vault.assistant.domain.repository.AssistantUnknownModelException
import com.cypressit.cyvault.feature.vault.assistant.domain.usecase.AskAssistantUseCase
import com.cypressit.cyvault.feature.vault.assistant.domain.usecase.LoadAssistantModelsUseCase
import com.cypressit.cyvault.feature.vault.assistant.domain.usecase.RateAnswerUseCase
import com.cypressit.cyvault.feature.vault.assistant.domain.usecase.SaveAssistantModelUseCase
import com.cypressit.cyvault.feature.vault.assistant.presentation.model.ModelOptionUi
import com.cypressit.cyvault.feature.vault.fake.FakeAssistantRepository
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.ExperimentalCoroutinesApi
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.test.StandardTestDispatcher
import kotlinx.coroutines.test.advanceUntilIdle
import kotlinx.coroutines.test.resetMain
import kotlinx.coroutines.test.runTest
import kotlinx.coroutines.test.setMain
import kotlin.test.AfterTest
import kotlin.test.BeforeTest
import kotlin.test.Test
import kotlin.test.assertEquals
import kotlin.test.assertFalse
import kotlin.test.assertNull
import kotlin.test.assertTrue

/** The settings dialog where the user picks the assistant's chat model. */
@OptIn(ExperimentalCoroutinesApi::class) // setMain, resetMain, advanceUntilIdle
class AssistantModelPickerViewModelTest {

    private val dispatcher = StandardTestDispatcher()
    private val repository = FakeAssistantRepository()

    @BeforeTest fun setUp() = Dispatchers.setMain(dispatcher)

    @AfterTest fun tearDown() = Dispatchers.resetMain()

    private fun viewModel() = AssistantViewModel(
        AskAssistantUseCase(repository),
        RateAnswerUseCase(repository),
        LoadAssistantModelsUseCase(repository),
        SaveAssistantModelUseCase(repository),
    )

    private val AssistantViewModel.picker: ModelPickerState
        get() = state.value.modelPicker

    private fun AssistantViewModel.send(question: String) {
        onIntent(AssistantIntent.QuestionChanged(question))
        onIntent(AssistantIntent.SendQuestion)
    }

    @Test
    fun startsClosedWithoutLoading() {
        val viewModel = viewModel()

        assertFalse(viewModel.picker.isOpen)
        assertEquals(0, repository.modelsCalls)
    }

    @Test
    fun settingsClicked_opensLoadingThenShowsTheModelsWithTheOneInUse() = runTest(dispatcher) {
        repository.savedModel = "gpt-5.4"
        val viewModel = viewModel()

        viewModel.onIntent(AssistantIntent.SettingsClicked)

        assertTrue(viewModel.picker.isOpen)
        assertTrue(viewModel.picker.isLoading)
        assertFalse(viewModel.picker.isConfirmEnabled)

        advanceUntilIdle()

        val picker = viewModel.picker
        assertFalse(picker.isLoading)
        assertTrue(picker.showsOptions)
        assertEquals(
            listOf(ModelOptionUi("gpt-5.4-mini", "GPT-5.4 mini"), ModelOptionUi("gpt-5.4", "GPT-5.4")),
            picker.options,
        )
        assertEquals("gpt-5.4", picker.selectedId)
        assertEquals("GPT-5.4", picker.pendingLabel)
        assertEquals("GPT-5.4", picker.selectedLabel)
    }

    @Test
    fun dismissDialog_closesIt_andReopeningUsesTheCachedModels() = runTest(dispatcher) {
        val viewModel = viewModel()
        viewModel.onIntent(AssistantIntent.SettingsClicked)
        advanceUntilIdle()

        viewModel.onIntent(AssistantIntent.DismissDialog)
        assertFalse(viewModel.picker.isOpen)

        viewModel.onIntent(AssistantIntent.SettingsClicked)
        advanceUntilIdle()
        assertTrue(viewModel.picker.isOpen)
        assertTrue(viewModel.picker.showsOptions)
        assertEquals(1, repository.modelsCalls)
    }

    @Test
    fun loadFailure_showsTheError_andRetryLoads() = runTest(dispatcher) {
        repository.modelsError = IllegalStateException("offline")
        val viewModel = viewModel()

        viewModel.onIntent(AssistantIntent.SettingsClicked)
        advanceUntilIdle()

        assertTrue(viewModel.picker.hasError)
        assertFalse(viewModel.picker.isLoading)
        assertFalse(viewModel.picker.isConfirmEnabled)

        repository.modelsError = null
        viewModel.onIntent(AssistantIntent.RetryModels)
        assertTrue(viewModel.picker.isLoading)
        assertFalse(viewModel.picker.hasError)
        advanceUntilIdle()

        assertTrue(viewModel.picker.showsOptions)
        assertEquals(2, repository.modelsCalls)
    }

    @Test
    fun loadFailure_questionsGoToTheDefault() = runTest(dispatcher) {
        repository.modelsError = IllegalStateException("offline")
        val viewModel = viewModel()
        viewModel.onIntent(AssistantIntent.SettingsClicked)
        advanceUntilIdle()
        viewModel.onIntent(AssistantIntent.DismissDialog)

        viewModel.send("Fruit?")
        advanceUntilIdle()

        assertEquals(listOf<String?>(null), repository.sentModels)
    }

    @Test
    fun menu_opensOnlyWithModelsAndClosesOnSelection() = runTest(dispatcher) {
        val viewModel = viewModel()
        viewModel.onIntent(AssistantIntent.SettingsClicked)

        viewModel.onIntent(AssistantIntent.ModelMenuExpandedChanged(true))
        assertFalse(viewModel.picker.isMenuExpanded)

        advanceUntilIdle()
        viewModel.onIntent(AssistantIntent.ModelMenuExpandedChanged(true))
        assertTrue(viewModel.picker.isMenuExpanded)

        viewModel.onIntent(AssistantIntent.ModelSelected("gpt-5.4"))
        assertFalse(viewModel.picker.isMenuExpanded)
        assertEquals("gpt-5.4", viewModel.picker.pendingId)
    }

    @Test
    fun selectThenConfirm_savesTheChoice_andTheNextQuestionUsesIt() = runTest(dispatcher) {
        val viewModel = viewModel()
        viewModel.onIntent(AssistantIntent.SettingsClicked)
        advanceUntilIdle()

        viewModel.onIntent(AssistantIntent.ModelSelected("gpt-5.4"))
        viewModel.onIntent(AssistantIntent.ConfirmModel)
        assertFalse(viewModel.picker.isOpen)
        advanceUntilIdle()

        assertEquals("gpt-5.4", repository.savedModel)
        assertEquals("gpt-5.4", viewModel.picker.selectedId)

        viewModel.send("Fruit?")
        advanceUntilIdle()
        assertEquals(listOf<String?>("gpt-5.4"), repository.sentModels)
    }

    @Test
    fun confirmingTheDefault_clearsTheChoice() = runTest(dispatcher) {
        repository.savedModel = "gpt-5.4"
        val viewModel = viewModel()
        viewModel.onIntent(AssistantIntent.SettingsClicked)
        advanceUntilIdle()

        viewModel.onIntent(AssistantIntent.ModelSelected("gpt-5.4-mini"))
        viewModel.onIntent(AssistantIntent.ConfirmModel)
        advanceUntilIdle()

        assertNull(repository.savedModel)
        assertEquals("gpt-5.4-mini", viewModel.picker.selectedId)
    }

    @Test
    fun selectThenCancel_keepsTheOldChoice() = runTest(dispatcher) {
        repository.savedModel = "gpt-5.4"
        val viewModel = viewModel()
        viewModel.onIntent(AssistantIntent.SettingsClicked)
        advanceUntilIdle()

        viewModel.onIntent(AssistantIntent.ModelSelected("gpt-5.4-mini"))
        viewModel.onIntent(AssistantIntent.DismissDialog)
        advanceUntilIdle()

        assertEquals("gpt-5.4", repository.savedModel)
        assertEquals("gpt-5.4", viewModel.picker.selectedId)

        viewModel.onIntent(AssistantIntent.SettingsClicked)
        assertEquals("gpt-5.4", viewModel.picker.pendingId)
    }

    @Test
    fun unlistedSelection_isIgnored() = runTest(dispatcher) {
        val viewModel = viewModel()
        viewModel.onIntent(AssistantIntent.SettingsClicked)
        advanceUntilIdle()

        viewModel.onIntent(AssistantIntent.ModelSelected("gpt-other"))

        assertEquals("gpt-5.4-mini", viewModel.picker.pendingId)
    }

    @Test
    fun saveFailure_keepsTheOldChoice_andReportsIt() = runTest(dispatcher) {
        repository.saveError = IllegalStateException("disk")
        val viewModel = viewModel()
        viewModel.onIntent(AssistantIntent.SettingsClicked)
        advanceUntilIdle()

        viewModel.onIntent(AssistantIntent.ModelSelected("gpt-5.4"))
        viewModel.onIntent(AssistantIntent.ConfirmModel)
        advanceUntilIdle()

        assertEquals("gpt-5.4-mini", viewModel.picker.selectedId)
        assertEquals(AssistantEffect.ModelSaveFailed, viewModel.effect.first())
    }

    @Test
    fun staleSavedChoice_fallsBackToTheDefaultOnLoad() = runTest(dispatcher) {
        repository.savedModel = "gpt-retired"
        val viewModel = viewModel()

        viewModel.onIntent(AssistantIntent.SettingsClicked)
        advanceUntilIdle()

        assertEquals("gpt-5.4-mini", viewModel.picker.selectedId)
        assertNull(repository.savedModel)
    }

    @Test
    fun unknownModel_clearsTheChoice_putsTheQuestionBack_andTellsTheUser() = runTest(dispatcher) {
        repository.savedModel = "gpt-5.4"
        val viewModel = viewModel()
        viewModel.onIntent(AssistantIntent.SettingsClicked)
        advanceUntilIdle()
        viewModel.onIntent(AssistantIntent.DismissDialog)

        repository.error = AssistantUnknownModelException()
        viewModel.send("Fruit?")
        advanceUntilIdle()

        assertEquals(AssistantEffect.AskFailed(AssistantError.UnknownModel), viewModel.effect.first())
        assertNull(repository.savedModel)
        assertEquals("Fruit?", viewModel.state.value.question)
        assertTrue(viewModel.state.value.messages.isEmpty())

        // The cached list may be out of date too: the dialog loads it again.
        assertNull(viewModel.picker.selectedId)
        viewModel.onIntent(AssistantIntent.SettingsClicked)
        advanceUntilIdle()
        assertEquals(2, repository.modelsCalls)
        assertEquals("gpt-5.4-mini", viewModel.picker.selectedId)

        repository.error = null
        viewModel.onIntent(AssistantIntent.DismissDialog)
        viewModel.onIntent(AssistantIntent.SendQuestion)
        advanceUntilIdle()
        assertEquals(listOf<String?>("gpt-5.4", null), repository.sentModels)
    }

    @Test
    fun termsClicked_closesTheDialogWithoutSavingAndOpensTheTerms() = runTest(dispatcher) {
        repository.savedModel = "gpt-5.4-mini"
        val viewModel = viewModel()
        viewModel.onIntent(AssistantIntent.SettingsClicked)
        advanceUntilIdle()
        viewModel.onIntent(AssistantIntent.ModelSelected("gpt-5.4"))

        viewModel.onIntent(AssistantIntent.TermsClicked)

        assertEquals(AssistantEffect.OpenTerms, viewModel.effect.first())
        assertFalse(viewModel.picker.isOpen)
        assertEquals("gpt-5.4-mini", viewModel.picker.pendingId)
        assertEquals("gpt-5.4-mini", repository.savedModel)
    }
}
