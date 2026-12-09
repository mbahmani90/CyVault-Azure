package com.cypressit.cyvault.feature.vault.home.presentation.ui

import androidx.compose.foundation.Image
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.combinedClickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.LazyListScope
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.filled.ExitToApp
import androidx.compose.material.icons.filled.Add
import androidx.compose.material.icons.filled.AddCard
import androidx.compose.material.icons.filled.AutoAwesome
import androidx.compose.material.icons.filled.BugReport
import androidx.compose.material.icons.filled.Close
import androidx.compose.material.icons.filled.Delete
import androidx.compose.material.icons.filled.Menu
import androidx.compose.material.icons.filled.PhotoCamera
import androidx.compose.material.icons.filled.SelectAll
import androidx.compose.material.icons.filled.SwapHoriz
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Card
import androidx.compose.material3.Checkbox
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.DrawerValue
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.LinearProgressIndicator
import androidx.compose.material3.ListItem
import androidx.compose.material3.ListItemDefaults
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.ModalDrawerSheet
import androidx.compose.material3.ModalNavigationDrawer
import androidx.compose.material3.NavigationDrawerItem
import androidx.compose.material3.Scaffold
import androidx.compose.material3.SmallFloatingActionButton
import androidx.compose.material3.SnackbarHost
import androidx.compose.material3.SnackbarHostState
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.material3.TopAppBar
import androidx.compose.material3.TopAppBarDefaults
import androidx.compose.material3.pulltorefresh.PullToRefreshBox
import androidx.compose.material3.rememberDrawerState
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.remember
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.text.font.FontStyle
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.paging.LoadState
import androidx.paging.compose.LazyPagingItems
import androidx.paging.compose.collectAsLazyPagingItems
import androidx.paging.compose.itemKey
import com.cypressit.cyvault.feature.vault.home.domain.model.Balance
import com.cypressit.cyvault.feature.vault.home.domain.model.BalanceType
import com.cypressit.cyvault.feature.vault.home.presentation.viewmodel.VaultHomeIntent
import com.cypressit.cyvault.feature.vault.home.presentation.viewmodel.VaultHomeState
import com.cypressit.cyvault.feature.vault.home.presentation.viewmodel.VaultHomeViewModel
import com.cypressit.cyvault.systemdesign.components.CyAvatar
import com.cypressit.cyvault.systemdesign.components.StatusBarIconsFor
import com.cypressit.cyvault.systemdesign.components.exposeTestTags
import com.cypressit.cyvault.systemdesign.theme.CyTheme
import com.cypressit.cyvault.testtags.DeleteBalanceDialogTags
import com.cypressit.cyvault.testtags.VaultHomeTags
import cyvault.vault.generated.resources.Res
import cyvault.vault.generated.resources.cards_masked_number
import cyvault.vault.generated.resources.cyvault_logo
import cyvault.vault.generated.resources.vault_home_add_item_cancel
import cyvault.vault.generated.resources.vault_home_add_item_description_fab
import cyvault.vault.generated.resources.vault_home_add_sample_balances
import cyvault.vault.generated.resources.vault_home_assistant_description
import cyvault.vault.generated.resources.vault_home_balance_delete_confirm
import cyvault.vault.generated.resources.vault_home_balance_delete_message
import cyvault.vault.generated.resources.vault_home_balance_delete_title
import cyvault.vault.generated.resources.vault_home_balance_received_from
import cyvault.vault.generated.resources.vault_home_balance_sent_to
import cyvault.vault.generated.resources.vault_home_balances_delete_message
import cyvault.vault.generated.resources.vault_home_balances_delete_title
import cyvault.vault.generated.resources.vault_home_balances_empty
import cyvault.vault.generated.resources.vault_home_balances_load_failed
import cyvault.vault.generated.resources.vault_home_balances_load_more_failed
import cyvault.vault.generated.resources.vault_home_balances_retry
import cyvault.vault.generated.resources.vault_home_cards
import cyvault.vault.generated.resources.vault_home_change_photo_description
import cyvault.vault.generated.resources.vault_home_edit_item_title
import cyvault.vault.generated.resources.vault_home_logo_description
import cyvault.vault.generated.resources.vault_home_open_menu_description
import cyvault.vault.generated.resources.vault_home_select_balance_description
import cyvault.vault.generated.resources.vault_home_selection_close_description
import cyvault.vault.generated.resources.vault_home_selection_count
import cyvault.vault.generated.resources.vault_home_selection_delete_description
import cyvault.vault.generated.resources.vault_home_selection_select_all_description
import cyvault.vault.generated.resources.vault_home_sign_out
import cyvault.vault.generated.resources.vault_home_sign_out_description
import cyvault.vault.generated.resources.vault_home_title
import cyvault.vault.generated.resources.vault_home_total_label
import cyvault.vault.generated.resources.vault_home_total_since
import cyvault.vault.generated.resources.vault_home_transfer_description
import org.jetbrains.compose.resources.decodeToImageBitmap
import org.jetbrains.compose.resources.painterResource
import org.jetbrains.compose.resources.pluralStringResource
import org.jetbrains.compose.resources.stringResource
import org.koin.compose.viewmodel.koinViewModel

// Readable on both the light and the dark surface.
private val IncomeGreen = Color(0xFF2E9E5B)

/**
 * `−€ 25.69`, or `+€ 25.69` / `€ 25.69` for a positive amount depending on [plusSign].
 * With [symbolAfter], the symbol follows the number: `−25.69 €`.
 */
internal fun formatAmount(
    amount: Double,
    currency: String,
    plusSign: Boolean = false,
    symbolAfter: Boolean = false,
): String {
    val sign = when {
        amount < 0 -> "−"
        plusSign -> "+"
        else -> ""
    }
    val number = kotlin.math.abs(amount).fmt2dp()
    val symbol = currencySymbol(currency)
    return if (symbolAfter) "$sign$number $symbol" else "$sign$symbol $number"
}

/** A transfer's title says which way the money went; the rest keep the user's title. */
@Composable
internal fun balanceTitle(balance: Balance): String = when (balance.type) {
    BalanceType.Transfer -> stringResource(Res.string.vault_home_balance_sent_to)
    BalanceType.Receive -> stringResource(Res.string.vault_home_balance_received_from)
    BalanceType.Purchase, BalanceType.Income -> balance.name
}

/** The second line: a transfer's other side, or the user's description. */
internal fun balanceSubtitle(balance: Balance): String =
    if (balance.type.isFromTransfer) balance.counterparty.orEmpty() else balance.description

private fun Double.fmt2dp(): String {
    // Round, not truncate: 25.69 + 5.98 is 31.669999… as a Double and must show as 31.67.
    val scaled = kotlin.math.round(this * 100).toLong()
    val intPart = scaled / 100
    val decPart = kotlin.math.abs(scaled % 100)
    return "$intPart.${decPart.toString().padStart(2, '0')}"
}

/**
 * The vault's home: total assets, the user's balances and cards, a drawer with add-card and
 * sign-out, and an add button that opens the add-item dialog.
 */
@OptIn(ExperimentalMaterial3Api::class)
@Composable
internal fun VaultHomeScreen(
    onAddCardClick: () -> Unit,
    onAssistantClick: () -> Unit,
    onSignedOut: () -> Unit,
    viewModel: VaultHomeViewModel = koinViewModel(),
) {
    val state by viewModel.state.collectAsState()
    val balances = viewModel.balances.collectAsLazyPagingItems()
    val drawerState = rememberDrawerState(DrawerValue.Closed)
    val snackBarHostState = remember { SnackbarHostState() }

    // Only Paging knows how the list's first page is going: the ViewModel decides what that means.
    val firstPageLoad = balances.loadState.refresh
    LaunchedEffect(firstPageLoad) {
        viewModel.onIntent(
            VaultHomeIntent.BalancesLoadChanged(
                isLoading = firstPageLoad is LoadState.Loading,
                hasFailed = firstPageLoad is LoadState.Error,
            ),
        )
    }

    VaultHomeScreenEffect(
        effects = viewModel.effect,
        drawerState = drawerState,
        snackBarHostState = snackBarHostState,
        onSignedOut = onSignedOut,
        onAddCard = onAddCardClick,
        onOpenAssistant = onAssistantClick,
        onRefreshBalances = balances::refresh,
    )

    // Back leaves selection mode before it leaves the screen.
    SystemBackHandler(enabled = state.isSelectionMode) {
        viewModel.onIntent(VaultHomeIntent.ClearBalanceSelection)
    }

    if (state.isTransferDialogVisible) {
        TransferDialog(state = state, onIntent = viewModel::onIntent)
    }

    if (state.isAddItemDialogVisible) {
        AddItemDialog(
            item = state.editingBalance,
            isSaving = state.isSavingBalance,
            cards = state.itemCards,
            card = state.itemCard,
            isLoadingCards = state.isLoadingItemCards,
            isCardMenuOpen = state.isItemCardMenuOpen,
            onCardMenuOpenChanged = { viewModel.onIntent(VaultHomeIntent.ItemCardMenuOpenChanged(it)) },
            onCardSelected = { viewModel.onIntent(VaultHomeIntent.ItemCardSelected(it)) },
            onDismiss = { viewModel.onIntent(VaultHomeIntent.DismissAddItemDialog) },
            onSave = { title, description, value, currency, date ->
                viewModel.onIntent(VaultHomeIntent.SaveItem(title, description, value, currency, date))
            },
            onDelete = { viewModel.onIntent(VaultHomeIntent.RequestDeleteEditingBalance) },
        )
    }

    state.pendingDeleteBalance?.let { balance ->
        DeleteBalancesDialog(
            title = stringResource(Res.string.vault_home_balance_delete_title),
            message = stringResource(Res.string.vault_home_balance_delete_message, balance.name),
            onConfirm = { viewModel.onIntent(VaultHomeIntent.ConfirmDeleteBalance) },
            onDismiss = { viewModel.onIntent(VaultHomeIntent.DismissDeleteBalance) },
        )
    }

    if (state.isDeleteSelectedConfirmVisible) {
        DeleteBalancesDialog(
            title = pluralStringResource(
                Res.plurals.vault_home_balances_delete_title,
                state.selectedBalanceCount,
                state.selectedBalanceCount,
            ),
            message = stringResource(Res.string.vault_home_balances_delete_message),
            onConfirm = { viewModel.onIntent(VaultHomeIntent.ConfirmDeleteSelectedBalances) },
            onDismiss = { viewModel.onIntent(VaultHomeIntent.DismissDeleteSelectedBalances) },
        )
    }

    // Platform actions are created here, next to the ViewModel, and passed down as lambdas.
    val pickProfilePhoto = rememberProfilePhotoPicker { photo ->
        viewModel.onIntent(VaultHomeIntent.ChangeProfilePhoto(photo))
    }

    // The top bar is drawn behind the status bar, so its icons must contrast with the bar.
    StatusBarIconsFor(barColor = CyTheme.brandColors.topBar)

    ModalNavigationDrawer(
        drawerState = drawerState,
        drawerContent = {
            ModalDrawerSheet {
                Spacer(Modifier.height(24.dp))
                DrawerHeader(
                    name = state.userName,
                    email = state.userEmail,
                    photo = state.profilePhoto,
                    isUpdatingPhoto = state.isUpdatingPhoto,
                    onChangePhotoClick = pickProfilePhoto,
                    modifier = Modifier.padding(horizontal = 24.dp),
                )
                Spacer(Modifier.height(16.dp))
                HorizontalDivider()
                Spacer(Modifier.height(8.dp))
                NavigationDrawerItem(
                    icon = { Icon(imageVector = Icons.Default.AddCard, contentDescription = null) },
                    label = { Text(stringResource(Res.string.vault_home_cards)) },
                    selected = false,
                    onClick = { viewModel.onIntent(VaultHomeIntent.AddCardFromDrawer) },
                    modifier = Modifier.padding(horizontal = 12.dp).testTag(VaultHomeTags.DRAWER_CARDS_ITEM),
                )
                if (state.canAddSampleBalances) {
                    NavigationDrawerItem(
                        icon = {
                            if (state.isAddingSampleBalances) {
                                CircularProgressIndicator(modifier = Modifier.size(24.dp), strokeWidth = 2.dp)
                            } else {
                                Icon(imageVector = Icons.Default.BugReport, contentDescription = null)
                            }
                        },
                        label = { Text(stringResource(Res.string.vault_home_add_sample_balances)) },
                        selected = false,
                        onClick = { viewModel.onIntent(VaultHomeIntent.AddSampleBalances) },
                        modifier = Modifier.padding(horizontal = 12.dp),
                    )
                }
                NavigationDrawerItem(
                    icon = {
                        Icon(
                            imageVector = Icons.AutoMirrored.Filled.ExitToApp,
                            contentDescription = stringResource(Res.string.vault_home_sign_out_description),
                        )
                    },
                    label = { Text(stringResource(Res.string.vault_home_sign_out)) },
                    selected = false,
                    onClick = { viewModel.onIntent(VaultHomeIntent.SignOut) },
                    modifier = Modifier.padding(horizontal = 12.dp),
                )
                // The app's logo sits at the bottom of the drawer.
                Spacer(Modifier.weight(1f))
                Image(
                    painter = painterResource(Res.drawable.cyvault_logo),
                    contentDescription = stringResource(Res.string.vault_home_logo_description),
                    modifier = Modifier
                        .align(Alignment.CenterHorizontally)
                        .padding(bottom = 24.dp)
                        .size(56.dp),
                )
            }
        },
    ) {
        Scaffold(
            snackbarHost = { SnackbarHost(snackBarHostState) },
            topBar = topBar@{
                if (state.isSelectionMode) {
                    SelectionTopBar(
                        selectedCount = state.selectedBalanceCount,
                        areAllSelected = state.areAllBalancesSelected,
                        isDeleting = state.isDeletingBalances,
                        onClose = { viewModel.onIntent(VaultHomeIntent.ClearBalanceSelection) },
                        onSelectAll = { viewModel.onIntent(VaultHomeIntent.SelectAllBalances) },
                        onDelete = { viewModel.onIntent(VaultHomeIntent.RequestDeleteSelectedBalances) },
                    )
                    return@topBar
                }
                TopAppBar(
                    title = {
                        Text(
                            text = stringResource(Res.string.vault_home_title),
                            style = MaterialTheme.typography.titleMedium,
                            fontWeight = FontWeight.Bold,
                            fontStyle = FontStyle.Italic,
                        )
                    },
                    colors = TopAppBarDefaults.topAppBarColors(
                        containerColor = CyTheme.brandColors.topBar,
                        titleContentColor = CyTheme.brandColors.onTopBar,
                        navigationIconContentColor = CyTheme.brandColors.onTopBar,
                        actionIconContentColor = CyTheme.brandColors.onTopBar,
                    ),
                    navigationIcon = {
                        IconButton(
                            onClick = { viewModel.onIntent(VaultHomeIntent.OpenDrawer) },
                            modifier = Modifier.testTag(VaultHomeTags.MENU_BUTTON),
                        ) {
                            Icon(
                                imageVector = Icons.Default.Menu,
                                contentDescription = stringResource(Res.string.vault_home_open_menu_description),
                            )
                        }
                    },
                    actions = {
                        IconButton(
                            onClick = { viewModel.onIntent(VaultHomeIntent.OpenAssistant) },
                            modifier = Modifier.testTag(VaultHomeTags.ASSISTANT_BUTTON),
                        ) {
                            Icon(
                                imageVector = Icons.Default.AutoAwesome,
                                contentDescription = stringResource(Res.string.vault_home_assistant_description),
                            )
                        }
                    },
                )
            },
        ) { paddingValues ->
            HomeContent(
                state = state,
                balances = balances,
                onAddItem = { viewModel.onIntent(VaultHomeIntent.ShowAddItemDialog) },
                onTransfer = { viewModel.onIntent(VaultHomeIntent.TransferClicked) },
                onClickBalance = { viewModel.onIntent(VaultHomeIntent.ClickBalance(it)) },
                onLongClickBalance = { viewModel.onIntent(VaultHomeIntent.LongClickBalance(it)) },
                onRefresh = { viewModel.onIntent(VaultHomeIntent.Refresh) },
                modifier = Modifier.padding(paddingValues),
            )
        }
    }
}

/** Replaces the brand top bar while balances are selected: close, count, select all, delete. */
@OptIn(ExperimentalMaterial3Api::class)
@Composable
private fun SelectionTopBar(
    selectedCount: Int,
    areAllSelected: Boolean,
    isDeleting: Boolean,
    onClose: () -> Unit,
    onSelectAll: () -> Unit,
    onDelete: () -> Unit,
) {
    TopAppBar(
        title = {
            Text(
                text = stringResource(Res.string.vault_home_selection_count, selectedCount),
                style = MaterialTheme.typography.titleMedium,
                modifier = Modifier.testTag(VaultHomeTags.SELECTION_COUNT_TEXT),
            )
        },
        colors = TopAppBarDefaults.topAppBarColors(
            containerColor = CyTheme.brandColors.topBar,
            titleContentColor = CyTheme.brandColors.onTopBar,
            navigationIconContentColor = CyTheme.brandColors.onTopBar,
            actionIconContentColor = CyTheme.brandColors.onTopBar,
        ),
        navigationIcon = {
            IconButton(onClick = onClose, modifier = Modifier.testTag(VaultHomeTags.SELECTION_CLOSE_BUTTON)) {
                Icon(
                    imageVector = Icons.Default.Close,
                    contentDescription = stringResource(Res.string.vault_home_selection_close_description),
                )
            }
        },
        actions = {
            IconButton(
                onClick = onSelectAll,
                enabled = !areAllSelected && !isDeleting,
                modifier = Modifier.testTag(VaultHomeTags.SELECTION_SELECT_ALL_BUTTON),
            ) {
                Icon(
                    imageVector = Icons.Default.SelectAll,
                    contentDescription = stringResource(Res.string.vault_home_selection_select_all_description),
                )
            }
            if (isDeleting) {
                // Same size as the icon button it replaces, so the bar doesn't shift.
                Box(modifier = Modifier.size(48.dp), contentAlignment = Alignment.Center) {
                    CircularProgressIndicator(
                        modifier = Modifier.size(24.dp),
                        strokeWidth = 2.dp,
                        color = CyTheme.brandColors.onTopBar,
                    )
                }
            } else {
                IconButton(onClick = onDelete, modifier = Modifier.testTag(VaultHomeTags.SELECTION_DELETE_BUTTON)) {
                    Icon(
                        imageVector = Icons.Default.Delete,
                        contentDescription = stringResource(Res.string.vault_home_selection_delete_description),
                    )
                }
            }
        },
    )
}

/** Asks before deleting one balance or the selected ones. */
@Composable
private fun DeleteBalancesDialog(
    title: String,
    message: String,
    onConfirm: () -> Unit,
    onDismiss: () -> Unit,
) {
    AlertDialog(
        onDismissRequest = onDismiss,
        // A dialog is its own window, so it needs exposeTestTags as well as the app root.
        modifier = Modifier.exposeTestTags().testTag(DeleteBalanceDialogTags.DIALOG),
        title = { Text(title) },
        text = { Text(message) },
        confirmButton = {
            TextButton(onClick = onConfirm, modifier = Modifier.testTag(DeleteBalanceDialogTags.CONFIRM_BUTTON)) {
                Text(stringResource(Res.string.vault_home_balance_delete_confirm))
            }
        },
        dismissButton = {
            TextButton(onClick = onDismiss, modifier = Modifier.testTag(DeleteBalanceDialogTags.CANCEL_BUTTON)) {
                Text(stringResource(Res.string.vault_home_add_item_cancel))
            }
        },
    )
}

/**
 * The signed-in user at the top of the drawer: avatar, name and email. Tapping the avatar
 * calls [onChangePhotoClick] to change the profile photo.
 */
@Composable
private fun DrawerHeader(
    name: String,
    email: String,
    photo: ByteArray?,
    isUpdatingPhoto: Boolean,
    onChangePhotoClick: () -> Unit,
    modifier: Modifier = Modifier,
) {
    val photoBitmap = remember(photo) { photo?.let { runCatching { it.decodeToImageBitmap() }.getOrNull() } }

    Column(
        modifier = modifier,
        verticalArrangement = Arrangement.spacedBy(4.dp),
    ) {
        Box {
            // Only the circle is clipped and clickable, so the badge can overlap its edge.
            CyAvatar(
                name = name,
                fallback = email,
                photo = photoBitmap,
                modifier = Modifier
                    .clip(CircleShape)
                    .clickable(
                        enabled = !isUpdatingPhoto,
                        onClickLabel = stringResource(Res.string.vault_home_change_photo_description),
                        onClick = onChangePhotoClick,
                    ),
            )
            if (isUpdatingPhoto) {
                CircularProgressIndicator(
                    modifier = Modifier
                        .matchParentSize()
                        .background(Color.Black.copy(alpha = 0.35f), CircleShape)
                        .padding(14.dp),
                    color = Color.White,
                    strokeWidth = 2.dp,
                )
            } else {
                Icon(
                    imageVector = Icons.Default.PhotoCamera,
                    contentDescription = stringResource(Res.string.vault_home_change_photo_description),
                    tint = MaterialTheme.colorScheme.onPrimary,
                    modifier = Modifier
                        .align(Alignment.BottomEnd)
                        .size(20.dp)
                        .background(MaterialTheme.colorScheme.primary, CircleShape)
                        .padding(3.dp),
                )
            }
        }
        Spacer(Modifier.height(8.dp))
        if (name.isNotBlank()) {
            Text(
                text = name,
                style = MaterialTheme.typography.titleMedium,
            )
        }
        if (email.isNotBlank()) {
            Text(
                text = email,
                style = MaterialTheme.typography.bodyMedium,
                color = MaterialTheme.colorScheme.onSurfaceVariant,
            )
        }
    }
}

@Composable
private fun BalanceDivider() {
    HorizontalDivider(
        modifier = Modifier.padding(horizontal = 16.dp),
        color = MaterialTheme.colorScheme.outlineVariant,
    )
}

/** Under the loaded rows: a progress bar while the next page loads, or a retry when it couldn't. */
private fun LazyListScope.balancesNextPageRow(balances: LazyPagingItems<Balance>) {
    when (balances.loadState.append) {
        is LoadState.Loading -> item(key = "balances-loading-more") { BalancesLoadingRow() }
        is LoadState.Error -> item(key = "balances-load-more-failed") {
            BalancesRetryRow(
                message = stringResource(Res.string.vault_home_balances_load_more_failed),
                onRetry = balances::retry,
            )
        }
        is LoadState.NotLoading -> Unit
    }
}

@Composable
private fun BalancesLoadingRow() {
    LinearProgressIndicator(
        modifier = Modifier
            .fillMaxWidth()
            .padding(horizontal = 16.dp, vertical = 8.dp),
        // Gray instead of the theme's accent: loading shouldn't draw the eye.
        color = MaterialTheme.colorScheme.onSurfaceVariant,
        trackColor = MaterialTheme.colorScheme.surfaceVariant,
    )
}

/** Total assets per currency, with the transfer and add buttons; a loading bar while it loads. */
@Composable
internal fun TotalBalanceCard(
    state: VaultHomeState,
    onTransfer: () -> Unit,
    onAddItem: () -> Unit,
    modifier: Modifier = Modifier,
) {
    Card(
        modifier = modifier
            .fillMaxWidth()
            .padding(16.dp),
    ) {
        Row(
            modifier = Modifier.padding(16.dp),
            verticalAlignment = Alignment.CenterVertically,
        ) {
            Column(
                modifier = Modifier.weight(1f),
                verticalArrangement = Arrangement.spacedBy(4.dp),
            ) {
                Text(
                    text = stringResource(Res.string.vault_home_total_label),
                    style = MaterialTheme.typography.labelMedium,
                    color = MaterialTheme.colorScheme.onSurfaceVariant,
                )
                if (state.isTotalLoading) {
                    TotalLoadingRow()
                } else {
                    TotalAmounts(state)
                }
            }
            SmallFloatingActionButton(
                onClick = onTransfer,
                modifier = Modifier.testTag(VaultHomeTags.TRANSFER_BUTTON),
            ) {
                Icon(
                    imageVector = Icons.Default.SwapHoriz,
                    contentDescription = stringResource(Res.string.vault_home_transfer_description),
                )
            }
            Spacer(Modifier.width(8.dp))
            SmallFloatingActionButton(
                onClick = onAddItem,
                modifier = Modifier.testTag(VaultHomeTags.ADD_ITEM_BUTTON),
            ) {
                Icon(
                    imageVector = Icons.Default.Add,
                    contentDescription = stringResource(Res.string.vault_home_add_item_description_fab),
                )
            }
        }
    }
}

// One line per currency, over all the balances; € 0.00 until there are any.
@Composable
private fun TotalAmounts(state: VaultHomeState) {
    state.balanceTotals.ifEmpty { listOf("EUR" to 0.0) }.forEach { (currency, total) ->
        Text(
            text = formatAmount(total, currency, symbolAfter = true),
            style = MaterialTheme.typography.headlineMedium,
        )
    }
    formatBalanceDate(state.oldestBalanceDate)?.let { since ->
        Text(
            text = stringResource(Res.string.vault_home_total_since, since),
            style = MaterialTheme.typography.bodySmall,
            color = MaterialTheme.colorScheme.onSurfaceVariant,
        )
    }
}

// Where the total goes while it loads, about as tall as one amount line so the card doesn't jump.
@Composable
private fun TotalLoadingRow() {
    LinearProgressIndicator(
        modifier = Modifier
            .fillMaxWidth()
            .padding(vertical = 16.dp)
            .testTag(VaultHomeTags.TOTAL_LOADING),
        // Gray, like the list's loading row.
        color = MaterialTheme.colorScheme.onSurfaceVariant,
        trackColor = MaterialTheme.colorScheme.surfaceVariant,
    )
}

@Composable
private fun BalancesRetryRow(message: String, onRetry: () -> Unit) {
    Row(
        modifier = Modifier
            .fillMaxWidth()
            .padding(horizontal = 16.dp, vertical = 8.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        Text(
            text = message,
            style = MaterialTheme.typography.bodyMedium,
            color = MaterialTheme.colorScheme.onSurfaceVariant,
            modifier = Modifier
                .weight(1f)
                .testTag(VaultHomeTags.BALANCES_LOAD_FAILED_TEXT),
        )
        TextButton(onClick = onRetry, modifier = Modifier.testTag(VaultHomeTags.BALANCES_RETRY_BUTTON)) {
            Text(stringResource(Res.string.vault_home_balances_retry))
        }
    }
}

/**
 * Total assets, then the user's balances and cards in one scrolling list. Pulling the list down
 * fetches them again.
 */
@OptIn(ExperimentalMaterial3Api::class)
@Composable
private fun HomeContent(
    state: VaultHomeState,
    balances: LazyPagingItems<Balance>,
    onAddItem: () -> Unit,
    onTransfer: () -> Unit,
    onClickBalance: (Balance) -> Unit,
    onLongClickBalance: (Balance) -> Unit,
    onRefresh: () -> Unit,
    modifier: Modifier = Modifier,
) {
    when {
        state.isLoading -> Box(
            modifier = modifier.fillMaxSize(),
            contentAlignment = Alignment.Center,
        ) {
            CircularProgressIndicator()
        }

        else -> Column(
            modifier = modifier.fillMaxSize(),
        ) {
            TotalBalanceCard(state = state, onTransfer = onTransfer, onAddItem = onAddItem)

            // Only the list pulls: the total card above stays where it is.
            PullToRefreshBox(
                isRefreshing = state.isRefreshing,
                onRefresh = onRefresh,
                modifier = Modifier.weight(1f),
            ) {
                // Fills the box, so a short list can still be pulled from its empty space.
                LazyColumn(modifier = Modifier.fillMaxSize().testTag(VaultHomeTags.BALANCE_LIST)) {
                    if (balances.itemCount == 0 && state.isLoadingBalances) {
                        item(key = "balances-loading") { BalancesLoadingRow() }
                    } else if (balances.itemCount == 0 && state.hasBalancesLoadFailed) {
                        // Nothing cached and nothing fetched: this isn't the same as having no balances.
                        item(key = "balances-load-failed") {
                            BalancesRetryRow(
                                message = stringResource(Res.string.vault_home_balances_load_failed),
                                onRetry = balances::retry,
                            )
                        }
                    } else if (balances.itemCount == 0) {
                        item(key = "balances-empty") {
                            Text(
                                text = stringResource(Res.string.vault_home_balances_empty),
                                style = MaterialTheme.typography.bodyMedium,
                                color = MaterialTheme.colorScheme.onSurfaceVariant,
                                modifier = Modifier
                                    .padding(horizontal = 16.dp, vertical = 8.dp)
                                    .testTag(VaultHomeTags.BALANCES_EMPTY_TEXT),
                            )
                        }
                    }
                    // Prefixed keys: a balance ID must never collide with a card ID in this list.
                    items(
                        count = balances.itemCount,
                        key = balances.itemKey { balance -> "balance-${balance.id}" },
                    ) { index ->
                        // Asking for the row is what tells Paging when to load the next page.
                        val balance = balances[index] ?: return@items
                        // The same line between rows as after the last one.
                        if (index > 0) BalanceDivider()
                        // The amount shows without a sign; its colour tells money in from money out.
                        val isIncome = !balance.type.isOutgoing
                        val isSelected = state.isBalanceSelected(balance.id)
                        ListItem(
                            // A check box only in selection mode, so normal rows keep their full width.
                            leadingContent = if (state.isSelectionMode) {
                                { Checkbox(checked = isSelected, onCheckedChange = null) }
                            } else {
                                null
                            },
                            colors = ListItemDefaults.colors(
                                // Neutral gray: the brand purple would compete with the amounts' colors.
                                containerColor = if (isSelected) {
                                    MaterialTheme.colorScheme.surfaceContainerHighest
                                } else {
                                    MaterialTheme.colorScheme.surface
                                },
                            ),
                            headlineContent = {
                                Text(balanceTitle(balance), maxLines = 1, overflow = TextOverflow.Ellipsis)
                            },
                            // Every row gets a second line, so rows without a description line up too.
                            supportingContent = {
                                Text(
                                    text = balanceSubtitle(balance).ifBlank { "-" },
                                    maxLines = 1,
                                    overflow = TextOverflow.Ellipsis,
                                )
                            },
                            trailingContent = {
                                Column(horizontalAlignment = Alignment.End) {
                                    Row(
                                        verticalAlignment = Alignment.CenterVertically,
                                        horizontalArrangement = Arrangement.spacedBy(8.dp),
                                    ) {
                                        // The card's name in gray, so it doesn't read as part of the amount.
                                        state.cardNameOf(balance)?.let { cardName ->
                                            Text(
                                                text = cardName,
                                                style = MaterialTheme.typography.bodyMedium,
                                                fontWeight = FontWeight.Bold,
                                                color = MaterialTheme.colorScheme.onSurfaceVariant,
                                                maxLines = 1,
                                                overflow = TextOverflow.Ellipsis,
                                            )
                                        }
                                        Text(
                                            text = formatAmount(
                                                kotlin.math.abs(balance.amount),
                                                balance.currency,
                                                symbolAfter = true,
                                            ),
                                            style = MaterialTheme.typography.bodyLarge,
                                            color = if (isIncome) IncomeGreen else MaterialTheme.colorScheme.error,
                                        )
                                    }
                                    formatBalanceDate(balance.date)?.let { date ->
                                        Text(
                                            text = date,
                                            style = MaterialTheme.typography.bodySmall,
                                            color = MaterialTheme.colorScheme.onSurfaceVariant,
                                        )
                                    }
                                }
                            },
                            // Tap edits, or selects in selection mode; a long press starts selection mode.
                            modifier = Modifier
                                .fillMaxWidth()
                                .testTag(VaultHomeTags.BALANCE_ROW)
                                .combinedClickable(
                                    onClickLabel = stringResource(
                                        if (state.isSelectionMode) {
                                            Res.string.vault_home_select_balance_description
                                        } else {
                                            Res.string.vault_home_edit_item_title
                                        },
                                    ),
                                    onLongClickLabel = stringResource(Res.string.vault_home_select_balance_description),
                                    onLongClick = { onLongClickBalance(balance) },
                                    onClick = { onClickBalance(balance) },
                                ),
                        )
                    }
                    // Only closes a list of rows; under the progress bar or empty text it's just noise.
                    if (balances.itemCount > 0) {
                        item(key = "balances-divider") { BalanceDivider() }
                    }
                    balancesNextPageRow(balances)

                    items(state.cards, key = { it.id }) { card ->
                        ListItem(
                            headlineContent = { Text(stringResource(Res.string.cards_masked_number, card.last4)) },
                            supportingContent = { Text(card.phoneNumber) },
                            modifier = Modifier.fillMaxWidth(),
                        )
                    }
                }
            }
        }
    }
}
