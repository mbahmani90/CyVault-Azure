package com.cypressit.cyvault.feature.vault

import androidx.compose.runtime.Composable
import androidx.compose.runtime.remember
import androidx.lifecycle.ViewModelStoreOwner
import androidx.lifecycle.viewmodel.compose.LocalViewModelStoreOwner
import com.cypressit.cyvault.feature.vault.addcard.presentation.ui.AddCardRoute
import com.cypressit.cyvault.feature.vault.assistant.presentation.ui.AssistantRoute
import com.cypressit.cyvault.feature.vault.di.UserSession
import com.cypressit.cyvault.feature.vault.terms.presentation.ui.TermsRoute
import org.koin.compose.getKoin
import org.koin.compose.viewmodel.koinViewModel
import org.koin.core.parameter.parametersOf
import com.cypressit.cyvault.feature.vault.home.presentation.ui.VaultHomeScreen as VaultHomeContent

/*
 * The vault feature's public screens. They only report events; the app module owns routes
 * and navigation, so this feature doesn't depend on Navigation Compose. Their ViewModels come
 * from the user's session scope, which sign-out closes.
 */

/** The vault's home: card list, drawer with sign-out, and buttons for add-card and the assistant. */
@Composable
fun VaultHomeScreen(
    onAddCardClick: () -> Unit,
    onAssistantClick: () -> Unit,
    onSignedOut: () -> Unit,
) {
    val koin = getKoin()
    val session = remember(koin) { UserSession.scope(koin) }
    VaultHomeContent(
        onAddCardClick = onAddCardClick,
        onAssistantClick = onAssistantClick,
        onSignedOut = {
            // Leave the vault first, then drop the user's data with their session.
            onSignedOut()
            UserSession.close(koin)
        },
        viewModel = koinViewModel(scope = session),
    )
}

/**
 * The AI assistant: questions about the user's own balances, answered as a conversation; it has its own back arrow.
 * [viewModelStoreOwner] decides how long the conversation lives: pass one that outlives this screen
 * (the home's back stack entry) so leaving and reopening the assistant keeps it.
 */
@Composable
fun AssistantScreen(
    onBack: () -> Unit,
    onOpenTerms: () -> Unit,
    viewModelStoreOwner: ViewModelStoreOwner = checkNotNull(LocalViewModelStoreOwner.current),
) {
    val koin = getKoin()
    val session = remember(koin) { UserSession.scope(koin) }
    AssistantRoute(
        onNavigateBack = onBack,
        onOpenTerms = onOpenTerms,
        viewModel = koinViewModel(viewModelStoreOwner = viewModelStoreOwner, scope = session),
    )
}

/** The user's cards, with a top-bar button that adds one; it has its own back arrow. */
@Composable
fun AddCardScreen(
    onBack: () -> Unit,
    onCardSaved: () -> Unit,
) {
    val koin = getKoin()
    val session = remember(koin) { UserSession.scope(koin) }
    AddCardRoute(
        onNavigateBack = onBack,
        onCardSaved = onCardSaved,
        viewModel = koinViewModel(scope = session),
    )
}

/**
 * The terms and risk notice on the app's first screen. When this device already accepted the current version it
 * calls [onAccepted] straight away; otherwise the user must tick the box and accept first. It has no back arrow:
 * Back leaves the app. The acceptance belongs to the device, so this needs no signed-in user.
 */
@Composable
fun TermsScreen(onAccepted: () -> Unit) {
    TermsRoute(
        onAccepted = onAccepted,
        onNavigateBack = null,
        viewModel = koinViewModel { parametersOf(false) },
    )
}

/** The same terms and risk notice, read-only, opened again from the settings; it has its own back arrow. */
@Composable
fun TermsNoticeScreen(onBack: () -> Unit) {
    TermsRoute(
        onAccepted = {},
        onNavigateBack = onBack,
        viewModel = koinViewModel { parametersOf(true) },
    )
}
