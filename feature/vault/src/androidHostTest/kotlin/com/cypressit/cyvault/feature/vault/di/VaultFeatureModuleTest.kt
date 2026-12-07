package com.cypressit.cyvault.feature.vault.di

import com.cypressit.cyvault.auth.AuthClient
import com.cypressit.cyvault.core.di.dispatcherModule
import com.cypressit.cyvault.devicekey.DeviceKeyStore
import com.cypressit.cyvault.feature.vault.addcard.presentation.viewmodel.AddCardViewModel
import com.cypressit.cyvault.feature.vault.device.domain.repository.DeviceRepository
import com.cypressit.cyvault.feature.vault.fake.FakeAuthClient
import com.cypressit.cyvault.feature.vault.fake.FakeDeviceKeyStore
import com.cypressit.cyvault.feature.vault.fake.FakePushTokens
import com.cypressit.cyvault.feature.vault.home.data.local.BalanceCacheDatabase
import com.cypressit.cyvault.feature.vault.home.domain.repository.AccountRepository
import com.cypressit.cyvault.feature.vault.home.domain.repository.BalanceRepository
import com.cypressit.cyvault.feature.vault.home.domain.repository.ProfilePhotoRepository
import com.cypressit.cyvault.feature.vault.home.presentation.viewmodel.VaultHomeViewModel
import com.cypressit.cyvault.push.PushTokens
import io.ktor.client.HttpClient
import io.ktor.client.engine.mock.MockEngine
import io.ktor.client.engine.mock.respond
import io.ktor.http.HttpStatusCode
import org.junit.After
import org.junit.Test
import org.junit.runner.RunWith
import org.koin.android.ext.koin.androidContext
import org.koin.dsl.koinApplication
import org.koin.dsl.module
import org.robolectric.RobolectricTestRunner
import org.robolectric.RuntimeEnvironment
import kotlin.test.assertNotNull

/**
 * Koin only finds a missing definition when it's asked for one, which crashes the app at runtime:
 * this resolves everything the vault screens ask for, with the other modules' parts faked.
 */
@RunWith(RobolectricTestRunner::class)
class VaultFeatureModuleTest {

    // What the app gets from :core, :auth, :devicekey and :push.
    private val otherModules = module {
        single { HttpClient(MockEngine { respond("", HttpStatusCode.NoContent) }) }
        single<AuthClient> { FakeAuthClient() }
        single<DeviceKeyStore> { FakeDeviceKeyStore() }
        single<PushTokens> { FakePushTokens() }
    }

    private val koin = koinApplication {
        androidContext(RuntimeEnvironment.getApplication())
        modules(dispatcherModule, otherModules, vaultFeatureModule)
    }.koin

    @After
    fun tearDown() {
        koin.get<BalanceCacheDatabase>().close()
        koin.close()
    }

    @Test
    fun singletons_canBeCreated() {
        assertNotNull(koin.get<AccountRepository>())
        assertNotNull(koin.get<DeviceRepository>())
    }

    @Test
    fun theSessionsRepositoriesAndViewModels_canBeCreated() {
        val session = UserSession.scope(koin)

        assertNotNull(session.get<BalanceRepository>())
        assertNotNull(session.get<ProfilePhotoRepository>())
        assertNotNull(session.get<VaultHomeViewModel>())
        assertNotNull(session.get<AddCardViewModel>())
    }
}
