package com.cypressit.cyvault.feature.vault.terms.presentation.ui

import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.selection.toggleable
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.Checkbox
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Scaffold
import androidx.compose.material3.SnackbarHost
import androidx.compose.material3.SnackbarHostState
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.remember
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.unit.dp
import com.cypressit.cyvault.feature.vault.terms.presentation.model.TermsSectionUi
import com.cypressit.cyvault.feature.vault.terms.presentation.viewmodel.TermsEffect
import com.cypressit.cyvault.feature.vault.terms.presentation.viewmodel.TermsIntent
import com.cypressit.cyvault.feature.vault.terms.presentation.viewmodel.TermsState
import com.cypressit.cyvault.feature.vault.terms.presentation.viewmodel.TermsViewModel
import com.cypressit.cyvault.systemdesign.components.CyButton
import com.cypressit.cyvault.systemdesign.components.CyTopAppBar
import com.cypressit.cyvault.testtags.TermsTags
import cyvault.vault.generated.resources.Res
import cyvault.vault.generated.resources.terms_accept
import cyvault.vault.generated.resources.terms_agree_checkbox
import cyvault.vault.generated.resources.terms_intro
import cyvault.vault.generated.resources.terms_save_failed
import cyvault.vault.generated.resources.terms_title
import org.jetbrains.compose.resources.getString
import org.jetbrains.compose.resources.stringResource

/** The only composable that knows the ViewModel: it collects state and effects for the screen. */
@Composable
internal fun TermsRoute(
    onAccepted: () -> Unit,
    onNavigateBack: (() -> Unit)?,
    viewModel: TermsViewModel,
) {
    val state by viewModel.state.collectAsState()
    val snackbarHostState = remember { SnackbarHostState() }

    LaunchedEffect(Unit) {
        viewModel.effect.collect { effect ->
            when (effect) {
                TermsEffect.Continue -> onAccepted()
                TermsEffect.SaveFailed -> snackbarHostState.showSnackbar(getString(Res.string.terms_save_failed))
            }
        }
    }

    TermsScreen(
        state = state,
        onIntent = viewModel::onIntent,
        snackbarHostState = snackbarHostState,
        onNavigateBack = onNavigateBack,
    )
}

/**
 * Stateless: renders [state] and reports every user action as a [TermsIntent]. [onNavigateBack] gives the top
 * bar a back arrow; the first-launch screen has none, so Back leaves the app.
 */
@Composable
internal fun TermsScreen(
    state: TermsState,
    onIntent: (TermsIntent) -> Unit,
    snackbarHostState: SnackbarHostState,
    onNavigateBack: (() -> Unit)?,
) {
    Scaffold(
        topBar = { CyTopAppBar(title = stringResource(Res.string.terms_title), onNavigateBack = onNavigateBack) },
        snackbarHost = { SnackbarHost(snackbarHostState, modifier = Modifier.testTag(TermsTags.SNACKBAR)) },
    ) { paddingValues ->
        if (!state.showsTerms) {
            Box(
                modifier = Modifier.fillMaxSize().padding(paddingValues).testTag(TermsTags.CHECKING),
                contentAlignment = Alignment.Center,
            ) {
                CircularProgressIndicator()
            }
            return@Scaffold
        }

        Column(modifier = Modifier.fillMaxSize().padding(paddingValues)) {
            TermsText(
                sections = state.sections,
                modifier = Modifier.weight(1f),
            )
            if (state.showsAcceptance) {
                HorizontalDivider()
                Acceptance(state = state, onIntent = onIntent)
            }
        }
    }
}

/** The terms, scrollable: a short intro, then each section's heading and text. */
@Composable
private fun TermsText(sections: List<TermsSectionUi>, modifier: Modifier = Modifier) {
    Column(
        modifier = modifier
            .fillMaxWidth()
            .verticalScroll(rememberScrollState())
            .padding(horizontal = 24.dp, vertical = 16.dp)
            .testTag(TermsTags.TEXT),
        verticalArrangement = Arrangement.spacedBy(8.dp),
    ) {
        Text(
            text = stringResource(Res.string.terms_intro),
            style = MaterialTheme.typography.bodyMedium,
            color = MaterialTheme.colorScheme.onSurfaceVariant,
        )
        sections.forEach { section ->
            Text(
                text = stringResource(section.title),
                style = MaterialTheme.typography.titleMedium,
                color = MaterialTheme.colorScheme.onSurface,
                modifier = Modifier.padding(top = 8.dp).testTag(TermsTags.SECTION_TITLE),
            )
            Text(
                text = stringResource(section.body),
                style = MaterialTheme.typography.bodyMedium,
                color = MaterialTheme.colorScheme.onSurface,
            )
        }
    }
}

/** The checkbox (its whole row is the touch target) and the Accept button it enables. */
@Composable
private fun Acceptance(state: TermsState, onIntent: (TermsIntent) -> Unit) {
    Column(
        modifier = Modifier
            .fillMaxWidth()
            .padding(horizontal = 24.dp, vertical = 16.dp),
        verticalArrangement = Arrangement.spacedBy(12.dp),
    ) {
        Row(
            modifier = Modifier
                .fillMaxWidth()
                .toggleable(
                    value = state.isAgreed,
                    enabled = !state.isSaving,
                    role = Role.Checkbox,
                    onValueChange = { onIntent(TermsIntent.AgreedChanged(it)) },
                )
                .testTag(TermsTags.AGREE_CHECKBOX),
            verticalAlignment = Alignment.CenterVertically,
        ) {
            Checkbox(checked = state.isAgreed, onCheckedChange = null, enabled = !state.isSaving)
            Text(
                text = stringResource(Res.string.terms_agree_checkbox),
                style = MaterialTheme.typography.bodyMedium,
                modifier = Modifier.padding(start = 12.dp),
            )
        }
        CyButton(
            text = stringResource(Res.string.terms_accept),
            onClick = { onIntent(TermsIntent.Accept) },
            enabled = state.isAcceptEnabled,
            isLoading = state.isSaving,
            modifier = Modifier.fillMaxWidth().testTag(TermsTags.ACCEPT_BUTTON),
        )
    }
}
