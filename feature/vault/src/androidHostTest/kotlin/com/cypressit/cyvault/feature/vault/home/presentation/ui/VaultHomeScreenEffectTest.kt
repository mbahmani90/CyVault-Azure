package com.cypressit.cyvault.feature.vault.home.presentation.ui

import androidx.compose.material3.DrawerState
import androidx.compose.material3.DrawerValue
import androidx.compose.material3.SnackbarHost
import androidx.compose.material3.SnackbarHostState
import androidx.compose.runtime.remember
import androidx.compose.ui.test.ComposeUiTest
import androidx.compose.ui.test.ExperimentalTestApi
import androidx.compose.ui.test.onAllNodesWithText
import androidx.compose.ui.test.v2.runComposeUiTest
import com.cypressit.cyvault.feature.vault.home.presentation.viewmodel.VaultHomeEffect
import com.cypressit.cyvault.systemdesign.theme.CyTheme
import kotlinx.coroutines.channels.Channel
import kotlinx.coroutines.flow.receiveAsFlow
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import kotlin.test.assertEquals

/** Each effect the home ViewModel sends: a navigation, a refresh, the drawer, or a snackbar. */
@OptIn(ExperimentalTestApi::class) // runComposeUiTest
@RunWith(RobolectricTestRunner::class)
class VaultHomeScreenEffectTest {

    private val effects = Channel<VaultHomeEffect>(Channel.UNLIMITED)
    private val drawerState = DrawerState(DrawerValue.Closed)

    private var signedOut = 0
    private var addCardClicks = 0
    private var refreshes = 0

    private fun ComposeUiTest.show() = setContent {
        CyTheme(darkTheme = false) {
            val snackBarHostState = remember { SnackbarHostState() }
            VaultHomeScreenEffect(
                effects = effects.receiveAsFlow(),
                drawerState = drawerState,
                snackBarHostState = snackBarHostState,
                onSignedOut = { signedOut++ },
                onAddCard = { addCardClicks++ },
                onRefreshBalances = { refreshes++ },
            )
            SnackbarHost(snackBarHostState)
        }
    }

    /** Sends [effect] and waits for its snackbar, which then times out so the next can show. */
    private fun ComposeUiTest.assertSnackbar(effect: VaultHomeEffect, text: String) {
        effects.trySend(effect)
        waitUntil(timeoutMillis = 10_000) {
            onAllNodesWithText(text, substring = true).fetchSemanticsNodes().isNotEmpty()
        }
    }

    @Test
    fun navigationAndRefreshEffects_callTheirCallbacks() = runComposeUiTest {
        show()

        effects.trySend(VaultHomeEffect.NavigateToLogin)
        effects.trySend(VaultHomeEffect.NavigateToAddCard)
        effects.trySend(VaultHomeEffect.RefreshBalances)
        waitUntil(timeoutMillis = 5_000) { refreshes == 1 }

        assertEquals(1, signedOut)
        assertEquals(1, addCardClicks)
    }

    @Test
    fun drawerEffects_openAndCloseTheDrawer() = runComposeUiTest {
        show()

        effects.trySend(VaultHomeEffect.OpenDrawer)
        waitUntil(timeoutMillis = 5_000) { drawerState.currentValue == DrawerValue.Open }
        effects.trySend(VaultHomeEffect.CloseDrawer)
        waitUntil(timeoutMillis = 5_000) { drawerState.currentValue == DrawerValue.Closed }
    }

    @Test
    fun errorEffects_showTheirMessages() = runComposeUiTest {
        show()

        assertSnackbar(VaultHomeEffect.ShowError("Something broke"), "Something broke")
        assertSnackbar(VaultHomeEffect.CardDeleted, "Card deleted")
        assertSnackbar(VaultHomeEffect.ProfilePhotoUpdated, "Profile photo updated")
        assertSnackbar(VaultHomeEffect.ProfilePhotoUpdateFailed, "Couldn't update your photo")
        assertSnackbar(VaultHomeEffect.BalanceSaved, "Balance saved")
        assertSnackbar(VaultHomeEffect.BalanceDeleted, "Balance deleted")
    }

    @Test
    fun balanceAndTransferEffects_showTheirMessages() = runComposeUiTest {
        show()

        assertSnackbar(VaultHomeEffect.BalancesDeleted(3), "3 balances deleted")
        assertSnackbar(VaultHomeEffect.BalanceRequestFailed, "Couldn't update your balances")
        assertSnackbar(VaultHomeEffect.TransferCardsLoadFailed, "Couldn't load your cards")
        assertSnackbar(VaultHomeEffect.TransferSent("10", "EUR", "+351912345678"), "Sent 10 EUR to +351912345678")
        assertSnackbar(VaultHomeEffect.SampleBalancesAdded(50), "Added 50 sample items")
        assertSnackbar(VaultHomeEffect.SampleBalancesNeedACard, "No cards yet")
    }
}
