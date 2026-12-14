package com.cypressit.cyvault.feature.vault.terms.presentation.ui

import androidx.compose.material3.SnackbarHostState
import androidx.compose.ui.test.ComposeUiTest
import androidx.compose.ui.test.ExperimentalTestApi
import androidx.compose.ui.test.assertCountEquals
import androidx.compose.ui.test.assertIsDisplayed
import androidx.compose.ui.test.assertIsEnabled
import androidx.compose.ui.test.assertIsNotEnabled
import androidx.compose.ui.test.assertIsOff
import androidx.compose.ui.test.assertIsOn
import androidx.compose.ui.test.hasText
import androidx.compose.ui.test.onAllNodesWithTag
import androidx.compose.ui.test.onAllNodesWithText
import androidx.compose.ui.test.onNodeWithTag
import androidx.compose.ui.test.onNodeWithText
import androidx.compose.ui.test.performClick
import androidx.compose.ui.test.performScrollToNode
import androidx.compose.ui.test.v2.runComposeUiTest
import com.cypressit.cyvault.feature.vault.fake.FakeTermsRepository
import com.cypressit.cyvault.feature.vault.terms.domain.model.TermsSection
import com.cypressit.cyvault.feature.vault.terms.domain.usecase.AcceptTermsUseCase
import com.cypressit.cyvault.feature.vault.terms.domain.usecase.IsTermsAcceptedUseCase
import com.cypressit.cyvault.feature.vault.terms.presentation.mapper.toUi
import com.cypressit.cyvault.feature.vault.terms.presentation.viewmodel.TermsIntent
import com.cypressit.cyvault.feature.vault.terms.presentation.viewmodel.TermsState
import com.cypressit.cyvault.feature.vault.terms.presentation.viewmodel.TermsViewModel
import com.cypressit.cyvault.systemdesign.theme.CyTheme
import com.cypressit.cyvault.testtags.TermsTags
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import kotlin.test.assertEquals

/** The stateless Terms screen in each of its states, and the route with a real ViewModel. */
@OptIn(ExperimentalTestApi::class) // runComposeUiTest
@RunWith(RobolectricTestRunner::class)
class TermsScreenTest {

    private val intents = mutableListOf<TermsIntent>()
    private val sections = TermsSection.entries.toUi()
    private val shown = TermsState(sections = sections)

    private fun ComposeUiTest.show(state: TermsState, onNavigateBack: (() -> Unit)? = null) = setContent {
        CyTheme(darkTheme = false) {
            TermsScreen(
                state = state,
                onIntent = { intents += it },
                snackbarHostState = SnackbarHostState(),
                onNavigateBack = onNavigateBack,
            )
        }
    }

    @Test
    fun checking_showsOnlyTheProgress() = runComposeUiTest {
        show(TermsState(sections = sections, isChecking = true))

        onNodeWithTag(TermsTags.CHECKING).assertIsDisplayed()
        onNodeWithTag(TermsTags.TEXT).assertDoesNotExist()
        onNodeWithTag(TermsTags.ACCEPT_BUTTON).assertDoesNotExist()
    }

    @Test
    fun shown_hasTheTitleEverySectionAndAcceptDisabled() = runComposeUiTest {
        show(shown)

        onAllNodesWithText("Terms and risk notice").assertCountEquals(1)
        onAllNodesWithTag(TermsTags.SECTION_TITLE).assertCountEquals(TermsSection.entries.size)
        onNodeWithText("Not investment advice").assertIsDisplayed()
        onNodeWithTag(TermsTags.TEXT).performScrollToNode(hasText("Changes to these terms"))
        onNodeWithText("Changes to these terms").assertIsDisplayed()
        onNodeWithTag(TermsTags.AGREE_CHECKBOX).assertIsOff()
        onNodeWithText("I have read and accept the terms and the risk notice").assertIsDisplayed()
        onNodeWithTag(TermsTags.ACCEPT_BUTTON).assertIsNotEnabled()
    }

    @Test
    fun tappingTheCheckbox_sendsAgreed() = runComposeUiTest {
        show(shown)

        onNodeWithTag(TermsTags.AGREE_CHECKBOX).performClick()

        assertEquals(listOf<TermsIntent>(TermsIntent.AgreedChanged(true)), intents)
    }

    @Test
    fun agreed_enablesAcceptWhichSendsAccept() = runComposeUiTest {
        show(shown.copy(isAgreed = true))

        onNodeWithTag(TermsTags.AGREE_CHECKBOX).assertIsOn()
        onNodeWithTag(TermsTags.ACCEPT_BUTTON).assertIsEnabled().performClick()

        assertEquals(listOf<TermsIntent>(TermsIntent.Accept), intents)
    }

    @Test
    fun readOnly_showsTheTextWithoutTheAcceptance() = runComposeUiTest {
        show(shown.copy(isReadOnly = true), onNavigateBack = {})

        onNodeWithTag(TermsTags.TEXT).assertIsDisplayed()
        onNodeWithTag(TermsTags.AGREE_CHECKBOX).assertDoesNotExist()
        onNodeWithTag(TermsTags.ACCEPT_BUTTON).assertDoesNotExist()
    }

    @Test
    fun route_tickAndAccept_continues() = runComposeUiTest {
        val repository = FakeTermsRepository()
        var accepted = 0
        // Built outside setContent: a ViewModel constructed in a composable is a lint error.
        val viewModel = TermsViewModel(false, IsTermsAcceptedUseCase(repository), AcceptTermsUseCase(repository))
        setContent {
            CyTheme(darkTheme = false) {
                TermsRoute(onAccepted = { accepted++ }, onNavigateBack = null, viewModel = viewModel)
            }
        }

        onNodeWithTag(TermsTags.AGREE_CHECKBOX).performClick()
        onNodeWithTag(TermsTags.ACCEPT_BUTTON).performClick()
        waitUntil(timeoutMillis = 5_000) { accepted == 1 }

        assertEquals(1, repository.saveCalls)
    }

    @Test
    fun route_saveFailure_showsASnackbar() = runComposeUiTest {
        val repository = FakeTermsRepository(saveError = IllegalStateException())
        val viewModel = TermsViewModel(false, IsTermsAcceptedUseCase(repository), AcceptTermsUseCase(repository))
        setContent {
            CyTheme(darkTheme = false) {
                TermsRoute(onAccepted = {}, onNavigateBack = null, viewModel = viewModel)
            }
        }

        onNodeWithTag(TermsTags.AGREE_CHECKBOX).performClick()
        onNodeWithTag(TermsTags.ACCEPT_BUTTON).performClick()

        waitUntil(timeoutMillis = 5_000) {
            onAllNodesWithText("Couldn't save your acceptance. Try again.").fetchSemanticsNodes().isNotEmpty()
        }
    }
}
