package com.cypressit.cyvault.feature.vault.terms.presentation.viewmodel

import com.cypressit.cyvault.feature.vault.fake.FakeTermsRepository
import com.cypressit.cyvault.feature.vault.terms.domain.model.TERMS_VERSION
import com.cypressit.cyvault.feature.vault.terms.domain.model.TermsAcceptance
import com.cypressit.cyvault.feature.vault.terms.domain.model.TermsSection
import com.cypressit.cyvault.feature.vault.terms.domain.usecase.AcceptTermsUseCase
import com.cypressit.cyvault.feature.vault.terms.domain.usecase.IsTermsAcceptedUseCase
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
import kotlin.test.assertTrue
import kotlin.time.Clock
import kotlin.time.Instant

@OptIn(ExperimentalCoroutinesApi::class) // setMain, resetMain, advanceUntilIdle
class TermsViewModelTest {

    private val dispatcher = StandardTestDispatcher()
    private val repository = FakeTermsRepository()
    private val now = Instant.fromEpochMilliseconds(1_765_700_000_000)
    private val clock = object : Clock {
        override fun now(): Instant = now
    }

    @BeforeTest fun setUp() = Dispatchers.setMain(dispatcher)

    @AfterTest fun tearDown() = Dispatchers.resetMain()

    private fun viewModel(readOnly: Boolean = false) =
        TermsViewModel(readOnly, IsTermsAcceptedUseCase(repository), AcceptTermsUseCase(repository, clock))

    @Test
    fun notAccepted_showsTheTermsWithAcceptDisabled() = runTest(dispatcher) {
        val viewModel = viewModel()
        assertFalse(viewModel.state.value.showsTerms)

        advanceUntilIdle()

        val state = viewModel.state.value
        assertTrue(state.showsTerms)
        assertTrue(state.showsAcceptance)
        assertFalse(state.isAgreed)
        assertFalse(state.isAcceptEnabled)
        assertEquals(TermsSection.entries.size, state.sections.size)
    }

    @Test
    fun alreadyAccepted_continuesWithoutShowingTheTerms() = runTest(dispatcher) {
        repository.saved = TermsAcceptance(TERMS_VERSION, now)
        val viewModel = viewModel()

        assertEquals(TermsEffect.Continue, viewModel.effect.first())
        assertFalse(viewModel.state.value.showsTerms)
    }

    @Test
    fun olderVersionAccepted_showsTheTermsAgain() = runTest(dispatcher) {
        repository.saved = TermsAcceptance(TERMS_VERSION - 1, now)
        val viewModel = viewModel()

        advanceUntilIdle()

        assertTrue(viewModel.state.value.showsAcceptance)
    }

    @Test
    fun ticking_enablesAcceptAndClearingDisablesIt() = runTest(dispatcher) {
        val viewModel = viewModel()
        advanceUntilIdle()

        viewModel.onIntent(TermsIntent.AgreedChanged(true))
        assertTrue(viewModel.state.value.isAcceptEnabled)

        viewModel.onIntent(TermsIntent.AgreedChanged(false))
        assertFalse(viewModel.state.value.isAcceptEnabled)
    }

    @Test
    fun accept_withoutTicking_savesNothing() = runTest(dispatcher) {
        val viewModel = viewModel()
        advanceUntilIdle()

        viewModel.onIntent(TermsIntent.Accept)
        advanceUntilIdle()

        assertEquals(0, repository.saveCalls)
    }

    @Test
    fun accept_savesTheCurrentVersionAndContinues() = runTest(dispatcher) {
        val viewModel = viewModel()
        advanceUntilIdle()
        viewModel.onIntent(TermsIntent.AgreedChanged(true))

        viewModel.onIntent(TermsIntent.Accept)
        assertTrue(viewModel.state.value.isSaving)
        assertFalse(viewModel.state.value.isAcceptEnabled)

        assertEquals(TermsEffect.Continue, viewModel.effect.first())
        assertEquals(TermsAcceptance(TERMS_VERSION, now), repository.saved)
        assertEquals(1, repository.saveCalls)
    }

    @Test
    fun accept_whenSavingFails_saysSoAndLetsTheUserTryAgain() = runTest(dispatcher) {
        repository.saveError = IllegalStateException()
        val viewModel = viewModel()
        advanceUntilIdle()
        viewModel.onIntent(TermsIntent.AgreedChanged(true))

        viewModel.onIntent(TermsIntent.Accept)

        assertEquals(TermsEffect.SaveFailed, viewModel.effect.first())
        assertFalse(viewModel.state.value.isSaving)
        assertTrue(viewModel.state.value.isAcceptEnabled)
    }

    @Test
    fun readOnly_showsTheTextOnlyAndNeverChecksOrSaves() = runTest(dispatcher) {
        val viewModel = viewModel(readOnly = true)
        advanceUntilIdle()

        viewModel.onIntent(TermsIntent.AgreedChanged(true))
        viewModel.onIntent(TermsIntent.Accept)
        advanceUntilIdle()

        val state = viewModel.state.value
        assertTrue(state.showsTerms)
        assertFalse(state.showsAcceptance)
        assertFalse(state.isAgreed)
        assertEquals(0, repository.saveCalls)
    }
}
