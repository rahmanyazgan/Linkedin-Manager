package com.rahmanyazgan.linkedinmanager

import android.annotation.SuppressLint
import android.graphics.Bitmap
import android.os.Bundle
import android.webkit.CookieManager
import android.webkit.WebResourceRequest
import android.webkit.WebView
import android.webkit.WebViewClient
import androidx.activity.ComponentActivity
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.compose.setContent
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.Image
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxHeight
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Button
import androidx.compose.material3.ButtonDefaults
import androidx.compose.material3.Checkbox
import androidx.compose.material3.DropdownMenu
import androidx.compose.material3.DropdownMenuItem
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.material3.lightColorScheme
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.asImageBitmap
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.platform.LocalConfiguration
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.compose.ui.viewinterop.AndroidView
import androidx.lifecycle.viewmodel.compose.viewModel
import com.rahmanyazgan.linkedinmanager.data.ConnectionItem
import com.rahmanyazgan.linkedinmanager.data.ConnectionStatus
import com.rahmanyazgan.linkedinmanager.data.CsvParser
import com.rahmanyazgan.linkedinmanager.data.InvitationItem
import com.rahmanyazgan.linkedinmanager.data.InvitationStatus
import com.rahmanyazgan.linkedinmanager.data.Loc
import com.rahmanyazgan.linkedinmanager.ui.LinkedInJs
import com.rahmanyazgan.linkedinmanager.ui.MainViewModel
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.Job
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import kotlinx.coroutines.suspendCancellableCoroutine
import org.json.JSONArray
import org.json.JSONObject
import org.json.JSONTokener
import kotlin.coroutines.resume
import kotlin.random.Random

class MainActivity : ComponentActivity() {
    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        setContent {
            MaterialTheme(
                colorScheme = lightColorScheme(
                    primary = Color(0xFF0F766E),
                    secondary = Color(0xFF0A66C2),
                    background = Color(0xFFF3F2EF),
                    surface = Color.White
                )
            ) {
                val vm: MainViewModel = viewModel()
                TabletRootScreen(vm)
            }
        }
    }
}

@Composable
private fun TabletRootScreen(vm: MainViewModel) {
    val config = LocalConfiguration.current
    val isEn = vm.isEn

    // Wide-screen guard if sideloaded onto a phone
    if (config.smallestScreenWidthDp < 600 && config.screenWidthDp < 720) {
        Box(
            modifier = Modifier
                .fillMaxSize()
                .background(Color(0xFFF3F2EF))
                .padding(32.dp),
            contentAlignment = Alignment.Center
        ) {
            Column(horizontalAlignment = Alignment.CenterHorizontally) {
                Text(
                    text = Loc.s("Sadece Tablet (Geniş Ekran) Desteklenir", "Tablet (Wide Screen) Only"),
                    fontSize = 20.sp,
                    fontWeight = FontWeight.Bold,
                    color = Color(0xFF0F766E)
                )
                Spacer(Modifier.height(10.dp))
                Text(
                    text = Loc.s(
                        "Bu uygulama 3 panelli geniş ekran (en az 600dp) tablet deneyimi için tasarlanmıştır.",
                        "This app is designed for wide-screen tablets (600dp+ smallest width) with a 3-pane layout."
                    ),
                    color = Color(0xFF374151)
                )
            }
        }
        return
    }

    val scope = rememberCoroutineScope()
    var webViewRef by remember { mutableStateOf<WebView?>(null) }
    var queueJob by remember { mutableStateOf<Job?>(null) }
    var invSyncJob by remember { mutableStateOf<Job?>(null) }
    var withdrawJob by remember { mutableStateOf<Job?>(null) }
    var pendingWithdrawTargets by remember { mutableStateOf<List<InvitationItem>?>(null) }
    var withdrawWarningMsg by remember { mutableStateOf<String?>(null) }
    var showDeleteDialog by remember { mutableStateOf(false) }
    var showExportMenu by remember { mutableStateOf(false) }
    var exportFullBackup by remember { mutableStateOf(false) }
    var groupInput by remember { mutableStateOf("") }
    var noteInput by remember { mutableStateOf("") }

    val importConnectionsLauncher = rememberLauncherForActivityResult(
        ActivityResultContracts.OpenDocument()
    ) { uri -> if (uri != null) vm.importConnectionsCsv(uri) }

    val importInvitationsLauncher = rememberLauncherForActivityResult(
        ActivityResultContracts.OpenDocument()
    ) { uri -> if (uri != null) vm.importInvitations(uri) }

    val importInteractionsLauncher = rememberLauncherForActivityResult(
        ActivityResultContracts.OpenMultipleDocuments()
    ) { uris -> if (uris.isNotEmpty()) vm.importInteractionCsvs(uris) }

    val exportCsvLauncher = rememberLauncherForActivityResult(
        ActivityResultContracts.CreateDocument("text/csv")
    ) { uri -> if (uri != null) vm.exportCsv(uri, exportFullBackup) }

    fun triggerInvitationPhotoExtract(wv: WebView?, inv: InvitationItem?) {
        if (wv == null || inv == null) return
        val expectedSlug = CsvParser.normalizeProfileSlug(inv.profileUrl)
        val currentSlug = CsvParser.normalizeProfileSlug(wv.url ?: "")
        if (expectedSlug.isNotEmpty() && currentSlug.isNotEmpty() && !expectedSlug.equals(currentSlug, ignoreCase = true)) return
        wv.evaluateJavascript(LinkedInJs.EXTRACT_PROFILE) { raw ->
            val unescaped = unquoteJsString(raw)
            if (unescaped.isNullOrBlank()) return@evaluateJavascript
            runCatching {
                val photoUrl = JSONObject(unescaped).optString("photo", "")
                if (photoUrl.isNotBlank()) vm.cacheInvitationPhoto(inv.key, photoUrl)
            }
        }
    }

    fun triggerProfileExtract(wv: WebView?, item: ConnectionItem?) {
        if (wv == null || item == null) return
        val expectedSlug = CsvParser.normalizeProfileSlug(item.url)
        val currentSlug = CsvParser.normalizeProfileSlug(wv.url ?: "")
        if (expectedSlug.isNotEmpty() && currentSlug.isNotEmpty() && !expectedSlug.equals(currentSlug, ignoreCase = true)) return
        wv.evaluateJavascript(LinkedInJs.EXTRACT_PROFILE) { raw ->
            val unescaped = unquoteJsString(raw)
            if (unescaped.isNullOrBlank()) return@evaluateJavascript
            runCatching {
                val json = JSONObject(unescaped)
                vm.applyProfileMetadata(
                    key = item.key,
                    photoUrl = json.optString("photo", ""),
                    location = json.optString("location", ""),
                    headline = json.optString("headline", ""),
                    notConnected = json.optBoolean("notConnected", false)
                )
            }
        }
    }

    suspend fun removeSingleInWebView(wv: WebView, item: ConnectionItem): Boolean {
        val slug = item.url.trimEnd('/').substringAfterLast('/', "")
        val cur = wv.url ?: ""
        if (slug.isEmpty() || !cur.contains(slug, ignoreCase = true)) {
            vm.activePreviewItem = item
            wv.loadUrl(item.url)
            delay(2600)
        }
        val moreRes = evalJsSuspend(wv, LinkedInJs.CLICK_MORE)
        if (moreRes != "clicked") return false
        delay(800)
        val remRes = evalJsSuspend(wv, LinkedInJs.CLICK_REMOVE)
        if (remRes != "clicked") return false
        delay(700)
        val modalRes = evalJsSuspend(wv, LinkedInJs.CONFIRM_MODAL)
        if (modalRes == "no_confirm_btn") return false
        vm.markRemovedFromWebView(item.key)
        return true
    }

    suspend fun ensureSentPage(wv: WebView) {
        if ((wv.url ?: "").contains("invitation-manager/sent", ignoreCase = true)) return
        vm.activePreviewItem = null
        wv.loadUrl(LinkedInJs.SENT_PAGE_URL)
        delay(3000)
    }

    suspend fun scrapeSentInvitations(wv: WebView): Pair<List<InvitationItem>, Map<String, String>> {
        val found = LinkedHashMap<String, InvitationItem>()
        val photos = LinkedHashMap<String, String>()
        vm.activePreviewItem = null
        if ((wv.url ?: "").contains("invitation-manager/sent", ignoreCase = true)) {
            evalJsSuspend(wv, "(() => { window.scrollTo(0, 0); return 'ok'; })();")
            delay(800)
        } else {
            wv.loadUrl(LinkedInJs.SENT_PAGE_URL)
            delay(3000)
        }
        var idle = 0
        for (round in 0 until 400) {
            val before = found.size
            val raw = evalJsSuspend(wv, LinkedInJs.SCRAPE_SENT)
            val arr = runCatching { JSONArray(raw.ifBlank { "[]" }) }.getOrDefault(JSONArray())
            for (i in 0 until arr.length()) {
                val o = arr.optJSONObject(i) ?: continue
                val slug = o.optString("slug", "")
                val name = o.optString("name", slug)
                if (slug.isEmpty() && name.isBlank()) continue
                val item = CsvParser.liveSentInvitation(slug, name, o.optString("sent", ""))
                val photo = o.optString("photo", "")
                if (photo.isNotBlank()) photos[item.key] = photo
                if (item.key !in found) found[item.key] = item
            }
            vm.invSyncCount = found.size
            idle = if (found.size > before) 0 else idle + 1
            val maxIdle = if (found.isEmpty()) 5 else 3
            if (idle >= maxIdle) break
            evalJsSuspend(wv, LinkedInJs.LOAD_MORE_SENT)
            delay(1800)
        }
        return found.values.toList() to photos
    }

    suspend fun withdrawSingleInWebView(wv: WebView, inv: InvitationItem): Pair<Boolean, String> {
        vm.activePreviewItem = null
        vm.activeInvitation = inv
        val slug = CsvParser.normalizeProfileSlug(inv.profileUrl)
        if (inv.profileUrl.isNotBlank()) {
            val currentSlug = CsvParser.normalizeProfileSlug(wv.url ?: "")
            if (slug.isEmpty() || !slug.equals(currentSlug, ignoreCase = true)) {
                wv.loadUrl(inv.profileUrl)
                delay(2400)
            }
            if (evalJsSuspend(wv, LinkedInJs.CLICK_PENDING) != "clicked") {
                delay(1000)
                if (evalJsSuspend(wv, LinkedInJs.CLICK_PENDING) != "clicked")
                    return false to Loc.s("'Beklemede / Pending' butonu bulunamadı.", "'Pending' button not found.")
            }
        } else {
            ensureSentPage(wv)
            val js = LinkedInJs.WITHDRAW_ON_SENT_PAGE
                .replace("__SLUG__", JSONObject.quote(slug))
                .replace("__NAME__", JSONObject.quote(inv.personName))
            var clicked = false
            for (i in 0 until 15) {
                if (evalJsSuspend(wv, js) == "clicked") { clicked = true; break }
                evalJsSuspend(wv, LinkedInJs.LOAD_MORE_SENT)
                delay(1500)
            }
            if (!clicked) return false to Loc.s("Gönderilenler sayfasında bulunamadı.", "Not found on Sent page.")
        }
        delay(900)
        var modalRes = evalJsSuspend(wv, LinkedInJs.CONFIRM_WITHDRAW_MODAL)
        if (modalRes != "confirmed") {
            delay(800)
            modalRes = evalJsSuspend(wv, LinkedInJs.CONFIRM_WITHDRAW_MODAL)
        }
        if (modalRes != "confirmed")
            return false to Loc.s("Onay penceresinde 'Geri al' bulunamadı.", "'Withdraw' confirm button not found.")

        // Wait for LinkedIn's withdraw POST to settle, then reload profile to verify server actually applied it.
        delay(1500)
        if (inv.profileUrl.isNotBlank()) {
            wv.loadUrl(inv.profileUrl)
            delay(2000)
            if (evalJsSuspend(wv, LinkedInJs.HAS_PENDING_BUTTON) == "pending") {
                return false to Loc.s(
                    "LinkedIn sunucusu iptali uygulamadı (sayfa yenilenince hâlâ 'Beklemede' — hız/günlük sınırına takılmış olabilirsiniz).",
                    "LinkedIn did not apply withdrawal on server (still 'Pending' after reload — rate limit likely hit)."
                )
            }
        }
        vm.markInvitationWithdrawn(inv.key)
        return true to ""
    }

    Column(
        modifier = Modifier
            .fillMaxSize()
            .background(Color(0xFFF3F2EF))
            .padding(10.dp)
    ) {
        // Top Header Bar
        Surface(shape = RoundedCornerShape(8.dp), color = Color.White, modifier = Modifier.fillMaxWidth()) {
            Row(
                modifier = Modifier.padding(horizontal = 12.dp, vertical = 8.dp),
                verticalAlignment = Alignment.CenterVertically
            ) {
                Column(modifier = Modifier.weight(1f)) {
                    Text(
                        text = Loc.s("LinkedIn Bağlantı Yöneticisi (Tablet)", "LinkedIn Connection Manager (Tablet)"),
                        fontSize = 18.sp,
                        fontWeight = FontWeight.Bold,
                        color = Color(0xFF0F766E),
                        maxLines = 1,
                        overflow = TextOverflow.Ellipsis
                    )
                    Text(
                        text = vm.statusMessage,
                        fontSize = 12.sp,
                        color = Color(0xFF4B5563),
                        maxLines = 1,
                        overflow = TextOverflow.Ellipsis
                    )
                }

                Row(horizontalArrangement = Arrangement.spacedBy(6.dp), verticalAlignment = Alignment.CenterVertically) {
                    CompactBtn(Loc.s("CSV İçe Aktar", "Import CSV"), Color(0xFF4B5563)) {
                        importConnectionsLauncher.launch(arrayOf("text/*", "application/octet-stream"))
                    }
                    CompactBtn(Loc.s("Etkileşim CSV", "Interactions"), Color(0xFF7C3AED)) {
                        importInteractionsLauncher.launch(arrayOf("text/*", "application/octet-stream"))
                    }
                    CompactBtn(Loc.s("Bölge Ara (1.)", "Region Search"), Color(0xFF0073B1)) {
                        vm.activePreviewItem = null
                        webViewRef?.loadUrl("https://www.linkedin.com/search/results/people/?network=%5B%22F%22%5D")
                    }
                    CompactBtn(
                        text = if (vm.isQueueRunning) Loc.s("Durdur", "Stop") else Loc.s("Kuyruğu Kaldır", "Run Queue"),
                        bg = if (vm.isQueueRunning) Color(0xFFB91C1C) else Color(0xFF991B1B)
                    ) {
                        if (vm.isQueueRunning) {
                            queueJob?.cancel()
                            vm.isQueueRunning = false
                            vm.statusMessage = Loc.s("Kuyruk durduruldu.", "Queue stopped.")
                        } else {
                            val wv = webViewRef ?: return@CompactBtn
                            val batch = vm.allItems
                                .filter { it.status == ConnectionStatus.REMOVE && it.url.isNotBlank() }
                                .take(vm.queueLimit.coerceIn(1, 100))
                            if (batch.isEmpty()) {
                                vm.statusMessage = Loc.s("'Silinecek' işaretli kişi yok.", "No connections marked 'To Remove'.")
                                return@CompactBtn
                            }
                            vm.isQueueRunning = true
                            queueJob = scope.launch {
                                var okCount = 0
                                try {
                                    for ((idx, person) in batch.withIndex()) {
                                        vm.statusMessage = Loc.s(
                                            "Kuyruk (${idx + 1}/${batch.size}): ${person.fullName}...",
                                            "Queue (${idx + 1}/${batch.size}): ${person.fullName}..."
                                        )
                                        if (removeSingleInWebView(wv, person)) okCount++
                                        if (idx + 1 < batch.size) {
                                            val minS = vm.delayMinSec.coerceIn(3, 30)
                                            val maxS = vm.delayMaxSec.coerceAtLeast(minS).coerceAtMost(45)
                                            delay(Random.nextLong(minS * 1000L, (maxS + 1) * 1000L))
                                        }
                                    }
                                    vm.statusMessage = Loc.s("Kuyruk bitti: $okCount kaldırıldı.", "Queue finished: $okCount removed.")
                                } catch (_: CancellationException) {
                                } finally {
                                    vm.isQueueRunning = false
                                }
                            }
                        }
                    }
                    Box {
                        CompactBtn(Loc.s("CSV Dışa Aktar", "Export CSV"), Color(0xFF057642)) {
                            showExportMenu = true
                        }
                        DropdownMenu(expanded = showExportMenu, onDismissRequest = { showExportMenu = false }) {
                            DropdownMenuItem(
                                text = { Text(Loc.s("Silinecekler Kuyruğu (CSV)", "Remove Queue (CSV)")) },
                                onClick = {
                                    showExportMenu = false
                                    exportFullBackup = false
                                    exportCsvLauncher.launch("remove_queue.csv")
                                }
                            )
                            DropdownMenuItem(
                                text = { Text(Loc.s("Tüm Bağlantılar - Tam Yedek", "All Connections - Full Backup")) },
                                onClick = {
                                    showExportMenu = false
                                    exportFullBackup = true
                                    exportCsvLauncher.launch("connections_full_backup.csv")
                                }
                            )
                        }
                    }
                    if (vm.canUndo()) {
                        CompactBtn(Loc.s("Geri Al", "Undo"), Color(0xFF334155)) { vm.undo() }
                    }
                    CompactBtn(if (isEn) "TR" else "EN", Color(0xFF1E293B)) { vm.toggleLanguage() }
                }
            }
        }

        Spacer(Modifier.height(8.dp))

        // Clickable Stats Strip
        val res = vm.filterResult
        Row(modifier = Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(6.dp)) {
            StatCard(Loc.s("Aktif Bağlantı", "Active"), res.active, Color(0xFF0A66C2), Modifier.weight(1f)) {
                vm.showingInvitationsTab = false
                vm.updateFilter { it.copy(showingRemovedTab = false, statusIndex = 0) }
            }
            StatCard(Loc.s("Kaldırılanlar", "Removed"), res.removed, Color(0xFF6D28D9), Modifier.weight(1f)) {
                vm.showingInvitationsTab = false
                vm.updateFilter { it.copy(showingRemovedTab = true) }
            }
            StatCard(Loc.s("Kalsın", "Keep"), res.keep, Color(0xFF057642), Modifier.weight(1f)) {
                vm.showingInvitationsTab = false
                vm.updateFilter { it.copy(showingRemovedTab = false, statusIndex = 2) }
            }
            StatCard(Loc.s("İncele", "Review"), res.review, Color(0xFFD97706), Modifier.weight(1f)) {
                vm.showingInvitationsTab = false
                vm.updateFilter { it.copy(showingRemovedTab = false, statusIndex = 3) }
            }
            StatCard(Loc.s("Silinecek", "To Remove"), res.remove, Color(0xFFCC1016), Modifier.weight(1f)) {
                vm.showingInvitationsTab = false
                vm.updateFilter { it.copy(showingRemovedTab = false, statusIndex = 4) }
            }
            StatCard(Loc.s("Görünen", "Visible"), if (vm.showingInvitationsTab) vm.filteredInvitations.size else res.filtered.size, Color(0xFF4F46E5), Modifier.weight(1f)) {}
        }

        Spacer(Modifier.height(8.dp))

        // 3-Pane Tablet Body
        Row(modifier = Modifier.weight(1f).fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(8.dp)) {
            // LEFT PANE: Filters & Automation Settings
            Surface(
                shape = RoundedCornerShape(8.dp),
                color = Color.White,
                modifier = Modifier.width(230.dp).fillMaxHeight()
            ) {
                Column(
                    modifier = Modifier.padding(10.dp).verticalScroll(rememberScrollState()),
                    verticalArrangement = Arrangement.spacedBy(8.dp)
                ) {
                    Text(Loc.s("Filtreleme ve Gruplama", "Filter & Group"), fontWeight = FontWeight.Bold, fontSize = 14.sp)

                    OutlinedTextField(
                        value = vm.filterState.query,
                        onValueChange = { q -> vm.updateFilter(debounce = true) { it.copy(query = q) } },
                        label = { Text(Loc.s("Arama", "Search"), fontSize = 12.sp) },
                        singleLine = true,
                        modifier = Modifier.fillMaxWidth()
                    )

                    val yearItems = listOf(Loc.s("Tüm Yıllar", "All Years")) + vm.years
                    FilterDropdown(
                        label = Loc.s("Bağlantı Yılı", "Year"),
                        items = yearItems,
                        selectedIndex = vm.filterState.yearIndex
                    ) { idx ->
                        vm.updateFilter { it.copy(yearIndex = idx, year = if (idx > 0) yearItems[idx] else "") }
                    }

                    val statusItems = listOf(
                        Loc.s("Tümü", "All"),
                        Loc.s("İşaretsiz", "Unmarked"),
                        Loc.s("Kalsın", "Keep"),
                        Loc.s("İncele", "Review"),
                        Loc.s("Silinecek", "To Remove")
                    )
                    FilterDropdown(
                        label = Loc.s("Durum", "Status"),
                        items = statusItems,
                        selectedIndex = vm.filterState.statusIndex
                    ) { idx -> vm.updateFilter { it.copy(statusIndex = idx) } }

                    val groupItems = listOf(Loc.s("Tüm Gruplar", "All Groups"), Loc.s("(Grupsuz)", "(No Group)")) + vm.groups
                    FilterDropdown(
                        label = Loc.s("Grup", "Group"),
                        items = groupItems,
                        selectedIndex = vm.filterState.groupIndex
                    ) { idx ->
                        vm.updateFilter { it.copy(groupIndex = idx, group = if (idx > 1) groupItems[idx] else "") }
                    }

                    val locItems = listOf(Loc.s("Tüm Konumlar", "All Locations"), Loc.s("(Konumsuz)", "(No Location)")) + vm.locations
                    FilterDropdown(
                        label = Loc.s("Konum", "Location"),
                        items = locItems,
                        selectedIndex = vm.filterState.locationIndex
                    ) { idx ->
                        vm.updateFilter { it.copy(locationIndex = idx, location = if (idx > 1) locItems[idx] else "") }
                    }

                    val interItems = listOf(
                        Loc.s("Tümü", "All"),
                        Loc.s("Etkileşim Var", "Has Interaction"),
                        Loc.s("Mesajlaşılanlar", "Messaged"),
                        Loc.s("Onaylaşılanlar", "Endorsed"),
                        Loc.s("Sıfır Etkileşim", "Zero Interaction"),
                        Loc.s("Beni Ekleyenler", "Incoming Invites"),
                        Loc.s("Benim Eklediklerim", "Sent by Me")
                    )
                    FilterDropdown(
                        label = Loc.s("Etkileşim", "Interaction"),
                        items = interItems,
                        selectedIndex = vm.filterState.interactionIndex
                    ) { idx -> vm.updateFilter { it.copy(interactionIndex = idx) } }

                    Row(verticalAlignment = Alignment.CenterVertically) {
                        Checkbox(checked = vm.autoPreview, onCheckedChange = { vm.autoPreview = it })
                        Text(Loc.s("Tıklayınca profili aç", "Open profile on tap"), fontSize = 12.sp)
                    }
                    Row(verticalAlignment = Alignment.CenterVertically) {
                        Checkbox(checked = vm.autoDetectRemoved, onCheckedChange = { vm.autoDetectRemoved = it })
                        Text(Loc.s("Kesilmişse otomatik gizle", "Auto-hide disconnected"), fontSize = 12.sp)
                    }

                    CompactBtn(Loc.s("Filtreleri Temizle", "Reset Filters"), Color(0xFF6B7280), Modifier.fillMaxWidth()) {
                        vm.resetFilters()
                    }
                }
            }

            // CENTER PANE: Tabs + Bulk Actions + Virtualized LazyColumn
            Surface(
                shape = RoundedCornerShape(8.dp),
                color = Color.White,
                modifier = Modifier.weight(1.25f).fillMaxHeight()
            ) {
                Column(modifier = Modifier.padding(10.dp).fillMaxSize()) {
                    // Equal-sized Tab Switcher + Permanent Delete
                    Row(modifier = Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(5.dp)) {
                        val onInv = vm.showingInvitationsTab
                        val onRemoved = !onInv && vm.filterState.showingRemovedTab
                        val onActive = !onInv && !onRemoved
                        CompactBtn(
                            text = Loc.s("Aktif (${res.active})", "Active (${res.active})"),
                            bg = if (onActive) Color(0xFF0A66C2) else Color(0xFFE5E7EB),
                            fg = if (onActive) Color.White else Color(0xFF374151),
                            modifier = Modifier.weight(1f)
                        ) {
                            vm.showingInvitationsTab = false
                            vm.updateFilter { it.copy(showingRemovedTab = false) }
                        }

                        CompactBtn(
                            text = Loc.s("Kaldırılan (${res.removed})", "Removed (${res.removed})"),
                            bg = if (onRemoved) Color(0xFF6D28D9) else Color(0xFFE5E7EB),
                            fg = if (onRemoved) Color.White else Color(0xFF374151),
                            modifier = Modifier.weight(1f)
                        ) {
                            vm.showingInvitationsTab = false
                            vm.updateFilter { it.copy(showingRemovedTab = true) }
                        }

                        CompactBtn(
                            text = Loc.s("Davetiyeler (${vm.pendingSentCount})", "Invitations (${vm.pendingSentCount})"),
                            bg = if (onInv) Color(0xFF0F766E) else Color(0xFFE5E7EB),
                            fg = if (onInv) Color.White else Color(0xFF374151),
                            modifier = Modifier.weight(1f)
                        ) {
                            vm.showingInvitationsTab = true
                            vm.applyInvitationsFilter()
                        }

                        CompactBtn(
                            text = Loc.s("DB'den Sil", "Purge DB"),
                            bg = Color(0xFF374151),
                            modifier = Modifier.weight(1f)
                        ) { if (!vm.showingInvitationsTab && vm.getTargetItems().isNotEmpty()) showDeleteDialog = true }
                    }

                    Spacer(Modifier.height(6.dp))

                    if (vm.showingInvitationsTab) {
                        // Invitations Toolbar
                        Row(
                            modifier = Modifier.fillMaxWidth(),
                            horizontalArrangement = Arrangement.spacedBy(5.dp),
                            verticalAlignment = Alignment.CenterVertically
                        ) {
                            CompactBtn(
                                text = if (vm.isInvSyncRunning) Loc.s("Durdur (${vm.invSyncCount})", "Stop (${vm.invSyncCount})")
                                       else Loc.s("LinkedIn'den Senkronize Et", "Sync LinkedIn"),
                                bg = Color(0xFF7C3AED)
                            ) {
                                if (vm.isInvSyncRunning) {
                                    invSyncJob?.cancel()
                                    vm.isInvSyncRunning = false
                                    vm.statusMessage = Loc.s("Tarama durduruldu.", "Sync stopped.")
                                } else {
                                    val wv = webViewRef ?: return@CompactBtn
                                    if (vm.isQueueRunning || vm.isWithdrawQueueRunning) return@CompactBtn
                                    vm.isInvSyncRunning = true
                                    vm.invSyncCount = 0
                                    vm.statusMessage = Loc.s("Gönderilen davetiyeler taranıyor...", "Scanning sent invitations...")
                                    invSyncJob = scope.launch {
                                        try {
                                            val (live, photos) = scrapeSentInvitations(wv)
                                            if (live.isEmpty()) {
                                                vm.statusMessage = Loc.s(
                                                    "Gönderilenler sayfasında bekleyen davetiye bulunamadı (oturumu kontrol edin).",
                                                    "No pending sent invitations found (check LinkedIn session)."
                                                )
                                            } else {
                                                vm.saveLiveSentInvitations(live, photos)
                                            }
                                        } catch (_: CancellationException) {
                                        } finally {
                                            vm.isInvSyncRunning = false
                                        }
                                    }
                                }
                            }
                            CompactBtn(Loc.s("ZIP / CSV", "Import ZIP/CSV"), Color(0xFF0F766E)) {
                                importInvitationsLauncher.launch(arrayOf("application/zip", "text/*", "application/octet-stream"))
                            }
                            CompactBtn(Loc.s("Gönderilenler", "Sent Page"), Color(0xFF0073B1)) {
                                vm.activePreviewItem = null
                                webViewRef?.loadUrl(LinkedInJs.SENT_PAGE_URL)
                            }
                            CompactBtn(
                                text = if (vm.isWithdrawQueueRunning) Loc.s("İptali Durdur", "Stop Withdraw")
                                       else Loc.s("Seçilenleri İptal Et", "Withdraw Selected"),
                                bg = Color(0xFFDC2626)
                            ) {
                                if (vm.isWithdrawQueueRunning) {
                                    withdrawJob?.cancel()
                                    vm.isWithdrawQueueRunning = false
                                    vm.statusMessage = Loc.s("İptal kuyruğu durduruldu.", "Withdraw queue stopped.")
                                } else {
                                    val targets = vm.getSelectedPendingInvitations()
                                    if (targets.isEmpty()) {
                                        vm.statusMessage = Loc.s("İptal edilecek bekleyen davetiye seçin.", "Select pending sent invitations first.")
                                    } else {
                                        pendingWithdrawTargets = targets
                                    }
                                }
                            }
                        }

                        Spacer(Modifier.height(6.dp))

                        val invFilters = listOf(
                            Loc.s("Bekleyen Gönderilenler", "Pending Sent"),
                            Loc.s("Tüm Gönderilenler", "All Sent"),
                            Loc.s("Alınan Davetiyeler", "Received"),
                            Loc.s("İptal Edilenler", "Withdrawn"),
                            Loc.s("Tümü", "All")
                        )
                        Row(
                            modifier = Modifier.fillMaxWidth(),
                            horizontalArrangement = Arrangement.spacedBy(8.dp),
                            verticalAlignment = Alignment.CenterVertically
                        ) {
                            Box(modifier = Modifier.weight(1f)) {
                                FilterDropdown(
                                    label = Loc.s("Davetiye Filtresi", "Invitation Filter"),
                                    items = invFilters,
                                    selectedIndex = vm.invFilterIndex
                                ) { vm.setInvFilter(it) }
                            }
                            Text(
                                text = Loc.s("Seçili: ${vm.selectedInvKeys.size}", "Selected: ${vm.selectedInvKeys.size}"),
                                fontSize = 12.sp,
                                fontWeight = FontWeight.SemiBold,
                                color = Color(0xFF0F766E)
                            )
                        }

                        Spacer(Modifier.height(6.dp))

                        Row(
                            modifier = Modifier
                                .fillMaxWidth()
                                .background(Color(0xFFF3F4F6), RoundedCornerShape(4.dp))
                                .padding(horizontal = 6.dp, vertical = 4.dp),
                            verticalAlignment = Alignment.CenterVertically
                        ) {
                            val allInvChecked = vm.filteredInvitations.isNotEmpty() && vm.filteredInvitations.all { vm.selectedInvKeys[it.key] == true }
                            Checkbox(checked = allInvChecked, onCheckedChange = { vm.toggleInvSelectAllVisible() }, modifier = Modifier.size(28.dp))
                            Spacer(Modifier.width(42.dp))
                            Text(Loc.s("Ad Soyad / Mesaj", "Name / Message"), fontSize = 12.sp, fontWeight = FontWeight.Bold, modifier = Modifier.weight(1.4f))
                            Text(Loc.s("Yön / Tarih", "Dir / Date"), fontSize = 12.sp, fontWeight = FontWeight.Bold, modifier = Modifier.weight(0.9f))
                            Text(Loc.s("Durum", "Status"), fontSize = 12.sp, fontWeight = FontWeight.Bold, modifier = Modifier.width(90.dp))
                        }

                        HorizontalDivider(color = Color(0xFFE5E7EB))

                        LazyColumn(modifier = Modifier.weight(1f).fillMaxWidth()) {
                            items(vm.filteredInvitations, key = { it.key }) { inv ->
                                val checked = vm.selectedInvKeys[inv.key] == true
                                val active = vm.activeInvitation?.key == inv.key
                                var invBmp by remember(inv.key, vm.avatarRefreshTick) { mutableStateOf<Bitmap?>(vm.avatarCache.getMemoryBitmap(inv.key)) }
                                LaunchedEffect(inv.key, vm.avatarRefreshTick) {
                                    if (invBmp == null && vm.avatarCache.hasCachedPhoto(inv.key)) {
                                        invBmp = vm.avatarCache.loadFromDisk(inv.key)
                                    }
                                }
                                Row(
                                    modifier = Modifier
                                        .fillMaxWidth()
                                        .background(if (active) Color(0xFFECFDF5) else Color.Transparent)
                                        .clickable {
                                            vm.activeInvitation = inv
                                            if (vm.autoPreview && inv.profileUrl.isNotBlank()) {
                                                vm.activePreviewItem = null
                                                webViewRef?.loadUrl(inv.profileUrl)
                                            }
                                        }
                                        .padding(horizontal = 6.dp, vertical = 6.dp),
                                    verticalAlignment = Alignment.CenterVertically
                                ) {
                                    Checkbox(checked = checked, onCheckedChange = { vm.toggleInvSelect(inv.key) }, modifier = Modifier.size(28.dp))
                                    Spacer(Modifier.width(6.dp))
                                    Box(
                                        modifier = Modifier.size(34.dp).clip(CircleShape).background(Color(0xFFDBEAFE)),
                                        contentAlignment = Alignment.Center
                                    ) {
                                        val loaded = invBmp
                                        if (loaded != null) {
                                            Image(bitmap = loaded.asImageBitmap(), contentDescription = null, contentScale = ContentScale.Crop, modifier = Modifier.fillMaxSize())
                                        } else {
                                            Text(inv.initials, fontSize = 12.sp, fontWeight = FontWeight.Bold, color = Color(0xFF1E40AF))
                                        }
                                    }
                                    Spacer(Modifier.width(8.dp))
                                    Column(modifier = Modifier.weight(1.4f)) {
                                        Text(inv.personName, fontSize = 13.sp, fontWeight = FontWeight.SemiBold, maxLines = 1, overflow = TextOverflow.Ellipsis)
                                        if (inv.message.isNotBlank()) {
                                            Text(inv.message, fontSize = 11.sp, color = Color(0xFF6B7280), maxLines = 1, overflow = TextOverflow.Ellipsis)
                                        }
                                    }
                                    Column(modifier = Modifier.weight(0.9f).padding(horizontal = 4.dp)) {
                                        Text(inv.directionLabel(), fontSize = 11.5.sp, color = Color(0xFF374151), maxLines = 1)
                                        Text(inv.sentAtRaw.ifBlank { "—" }, fontSize = 11.sp, color = Color(0xFF6B7280), maxLines = 1)
                                    }
                                    val stColor = when {
                                        inv.status == InvitationStatus.WITHDRAWN -> Color(0xFFDC2626)
                                        inv.isConnected -> Color(0xFF057642)
                                        inv.status == InvitationStatus.CLOSED -> Color(0xFF6B7280)
                                        else -> Color(0xFFD97706)
                                    }
                                    Text(
                                        text = inv.statusLabel(),
                                        fontSize = 11.5.sp,
                                        fontWeight = FontWeight.SemiBold,
                                        color = stColor,
                                        modifier = Modifier.width(90.dp),
                                        maxLines = 1,
                                        overflow = TextOverflow.Ellipsis
                                    )
                                }
                                HorizontalDivider(color = Color(0xFFF1F5F9))
                            }
                        }
                    } else {
                    // Bulk status buttons
                    Row(
                        modifier = Modifier.fillMaxWidth(),
                        horizontalArrangement = Arrangement.spacedBy(5.dp),
                        verticalAlignment = Alignment.CenterVertically
                    ) {
                        CompactBtn(Loc.s("Kalsın", "Keep"), Color(0xFF057642)) { vm.setStatusForSelected(ConnectionStatus.KEEP) }
                        CompactBtn(Loc.s("İncele", "Review"), Color(0xFFD97706)) { vm.setStatusForSelected(ConnectionStatus.REVIEW) }
                        CompactBtn(Loc.s("Silinecek", "Remove"), Color(0xFFCC1016)) { vm.setStatusForSelected(ConnectionStatus.REMOVE) }
                        CompactBtn(Loc.s("Temizle", "Clear"), Color(0xFF6B7280)) { vm.setStatusForSelected(ConnectionStatus.UNMARKED) }
                        if (vm.filterState.showingRemovedTab) {
                            CompactBtn(Loc.s("Aktife Al", "Restore"), Color(0xFF059669)) {
                                vm.setStatusForSelected(ConnectionStatus.UNMARKED)
                            }
                        }
                        Spacer(Modifier.weight(1f))
                        Text(
                            text = Loc.s("Seçili: ${vm.selectedKeys.size}", "Selected: ${vm.selectedKeys.size}"),
                            fontSize = 12.sp,
                            fontWeight = FontWeight.SemiBold,
                            color = Color(0xFF0A66C2)
                        )
                    }

                    Spacer(Modifier.height(6.dp))

                    // Group & Note quick bar
                    Row(
                        modifier = Modifier.fillMaxWidth(),
                        horizontalArrangement = Arrangement.spacedBy(6.dp),
                        verticalAlignment = Alignment.CenterVertically
                    ) {
                        OutlinedTextField(
                            value = groupInput,
                            onValueChange = { groupInput = it },
                            placeholder = { Text(Loc.s("Grup adı", "Group name"), fontSize = 12.sp) },
                            singleLine = true,
                            modifier = Modifier.weight(1f).height(48.dp)
                        )
                        CompactBtn(Loc.s("Gruba Ata", "Set Group"), Color(0xFF4F46E5)) { vm.assignGroup(groupInput) }

                        OutlinedTextField(
                            value = noteInput,
                            onValueChange = { noteInput = it },
                            placeholder = { Text(Loc.s("Not", "Note"), fontSize = 12.sp) },
                            singleLine = true,
                            modifier = Modifier.weight(1f).height(48.dp)
                        )
                        CompactBtn(Loc.s("Not Ekle", "Set Note"), Color(0xFF4B5563)) { vm.assignNote(noteInput) }
                    }

                    Spacer(Modifier.height(6.dp))

                    // List header with Select All checkbox
                    Row(
                        modifier = Modifier
                            .fillMaxWidth()
                            .background(Color(0xFFF3F4F6), RoundedCornerShape(4.dp))
                            .padding(horizontal = 6.dp, vertical = 4.dp),
                        verticalAlignment = Alignment.CenterVertically
                    ) {
                        val allChecked = res.filtered.isNotEmpty() && res.filtered.all { vm.selectedKeys[it.key] == true }
                        Checkbox(checked = allChecked, onCheckedChange = { vm.toggleSelectAllVisible() }, modifier = Modifier.size(28.dp))
                        Spacer(Modifier.width(42.dp))
                        Text(Loc.s("Ad Soyad / Unvan", "Name / Headline"), fontSize = 12.sp, fontWeight = FontWeight.Bold, modifier = Modifier.weight(1.4f))
                        Text(Loc.s("Konum / Etkileşim", "Location / Interaction"), fontSize = 12.sp, fontWeight = FontWeight.Bold, modifier = Modifier.weight(1f))
                        Text(Loc.s("Durum", "Status"), fontSize = 12.sp, fontWeight = FontWeight.Bold, modifier = Modifier.width(74.dp))
                    }

                    HorizontalDivider(color = Color(0xFFE5E7EB))

                    LazyColumn(modifier = Modifier.weight(1f).fillMaxWidth()) {
                        items(res.filtered, key = { it.key }) { item ->
                            val checked = vm.selectedKeys[item.key] == true
                            val active = vm.activePreviewItem?.key == item.key
                            ConnectionRow(
                                item = item,
                                isEn = isEn,
                                checked = checked,
                                isActive = active,
                                avatarTick = vm.avatarRefreshTick,
                                vm = vm,
                                onToggleCheck = { vm.toggleSelect(item.key) },
                                onRowClick = {
                                    vm.activePreviewItem = item
                                    if (vm.autoPreview && item.url.isNotBlank()) {
                                        webViewRef?.loadUrl(item.url)
                                    }
                                }
                            )
                            HorizontalDivider(color = Color(0xFFF1F5F9))
                        }
                    }
                    }
                }
            }

            // RIGHT PANE: Embedded LinkedIn WebView
            Surface(
                shape = RoundedCornerShape(8.dp),
                color = Color.White,
                modifier = Modifier.weight(1.0f).fillMaxHeight()
            ) {
                Column(modifier = Modifier.padding(8.dp).fillMaxSize()) {
                    Row(
                        modifier = Modifier.fillMaxWidth().padding(bottom = 6.dp),
                        verticalAlignment = Alignment.CenterVertically
                    ) {
                        Text(
                            text = Loc.s("LinkedIn Canlı Önizleme", "LinkedIn Live Preview"),
                            fontSize = 13.sp,
                            fontWeight = FontWeight.Bold,
                            color = Color(0xFF0F766E),
                            modifier = Modifier.weight(1f)
                        )
                        Row(horizontalArrangement = Arrangement.spacedBy(5.dp)) {
                            CompactBtn(Loc.s("Ana Sayfa", "Home"), Color(0xFF4B5563)) {
                                vm.activePreviewItem = null
                                webViewRef?.loadUrl("https://www.linkedin.com/feed/")
                            }
                            CompactBtn(Loc.s("Fotoyu Çek", "Fetch"), Color(0xFF057642)) {
                                if (vm.showingInvitationsTab) triggerInvitationPhotoExtract(webViewRef, vm.activeInvitation)
                                else triggerProfileExtract(webViewRef, vm.activePreviewItem)
                            }
                            CompactBtn(
                                text = if (vm.showingInvitationsTab) Loc.s("Davetiyeyi Geri Al", "Withdraw")
                                       else Loc.s("Bu Kişiyi Kaldır", "Remove"),
                                bg = Color(0xFFDC2626)
                            ) {
                                if (vm.showingInvitationsTab) {
                                    val target = vm.activeInvitation ?: return@CompactBtn
                                    pendingWithdrawTargets = listOf(target)
                                    return@CompactBtn
                                }
                                val wv = webViewRef ?: return@CompactBtn
                                val target = vm.activePreviewItem ?: return@CompactBtn
                                scope.launch {
                                    vm.statusMessage = Loc.s("Kaldırılıyor: ${target.fullName}...", "Removing: ${target.fullName}...")
                                    val ok = removeSingleInWebView(wv, target)
                                    if (!ok) {
                                        vm.statusMessage = Loc.s(
                                            "Kaldırma butonu bulunamadı (oturum/sayfa kontrol edin).",
                                            "Remove button not found (check session/page)."
                                        )
                                    }
                                }
                            }
                        }
                    }

                    AndroidView(
                        modifier = Modifier.weight(1f).fillMaxWidth().clip(RoundedCornerShape(6.dp)),
                        factory = { ctx ->
                            WebView(ctx).apply {
                                @SuppressLint("SetJavaScriptEnabled")
                                settings.javaScriptEnabled = true
                                settings.domStorageEnabled = true
                                settings.useWideViewPort = true
                                settings.loadWithOverviewMode = true
                                // Desktop-friendly UA on tablet so full LinkedIn profile actions appear cleanly
                                settings.userAgentString =
                                    "Mozilla/5.0 (X11; Linux x86_64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36"
                                CookieManager.getInstance().setAcceptCookie(true)
                                CookieManager.getInstance().setAcceptThirdPartyCookies(this, true)
                                webViewClient = object : WebViewClient() {
                                    override fun shouldOverrideUrlLoading(view: WebView?, request: WebResourceRequest?): Boolean = false
                                    override fun onPageFinished(view: WebView?, url: String?) {
                                        super.onPageFinished(view, url)
                                        if (url != null && url.contains("linkedin.com/in/", ignoreCase = true) &&
                                            !vm.isQueueRunning && !vm.isInvSyncRunning && !vm.isWithdrawQueueRunning) {
                                            val current = vm.activePreviewItem
                                            val currentInv = vm.activeInvitation
                                            if (current != null) {
                                                view?.postDelayed({ triggerProfileExtract(view, current) }, 1300)
                                            } else if (currentInv != null) {
                                                view?.postDelayed({ triggerInvitationPhotoExtract(view, currentInv) }, 1300)
                                            }
                                        }
                                    }
                                }
                                loadUrl("https://www.linkedin.com/feed/")
                                webViewRef = this
                            }
                        }
                    )
                }
            }
        }
    }

    if (showDeleteDialog) {
        val count = vm.getTargetItems().size
        AlertDialog(
            onDismissRequest = { showDeleteDialog = false },
            title = { Text(Loc.s("Veritabanından Kalıcı Sil", "Delete Permanently")) },
            text = {
                Text(
                    Loc.s(
                        "Seçili $count kişi connections.db veritabanından kalıcı olarak silinecek. Devam etmek istiyor musunuz?",
                        "Permanently delete $count selected records from connections.db?"
                    )
                )
            },
            confirmButton = {
                TextButton(onClick = {
                    showDeleteDialog = false
                    vm.deleteSelectedPermanently()
                }) { Text(Loc.s("Sil", "Delete"), color = Color(0xFFDC2626)) }
            },
            dismissButton = {
                TextButton(onClick = { showDeleteDialog = false }) { Text(Loc.s("İptal", "Cancel")) }
            }
        )
    }

    pendingWithdrawTargets?.let { targets ->
        val minS = vm.delayMinSec.coerceIn(2, 60)
        val maxS = vm.delayMaxSec.coerceAtLeast(minS).coerceAtMost(120)
        AlertDialog(
            onDismissRequest = { pendingWithdrawTargets = null },
            title = { Text(Loc.s("Davetiye İptal Onayı", "Confirm Withdraw")) },
            text = {
                Text(
                    if (targets.size == 1) Loc.s(
                        "${targets[0].personName} kişisine gönderilen davetiyeyi geri almak istiyor musunuz?",
                        "Withdraw sent invitation to ${targets[0].personName}?"
                    ) else Loc.s(
                        "${targets.size} davetiye sırayla geri alınacak ($minS-$maxS sn bekleme). Devam edilsin mi?",
                        "Withdraw ${targets.size} invitations sequentially ($minS-${maxS}s delay)?"
                    )
                )
            },
            confirmButton = {
                TextButton(onClick = {
                    val list = targets
                    pendingWithdrawTargets = null
                    val wv = webViewRef ?: return@TextButton
                    if (vm.isWithdrawQueueRunning || vm.isInvSyncRunning || vm.isQueueRunning) return@TextButton
                    vm.isWithdrawQueueRunning = true
                    withdrawJob = scope.launch {
                        var okCount = 0
                        var failCount = 0
                        var lastErr = ""
                        try {
                            for ((idx, inv) in list.withIndex()) {
                                vm.statusMessage = Loc.s(
                                    "İptal ediliyor (${idx + 1}/${list.size}): ${inv.personName}...",
                                    "Withdrawing (${idx + 1}/${list.size}): ${inv.personName}..."
                                )
                                val (ok, err) = withdrawSingleInWebView(wv, inv)
                                if (ok) okCount++ else {
                                    failCount++
                                    lastErr = "${inv.personName}: $err"
                                    if ("sunucusu" in err || "rate limit" in err) break
                                }
                                if (idx + 1 < list.size) {
                                    delay(Random.nextLong(minS * 1000L, (maxS + 1) * 1000L))
                                }
                            }
                            vm.statusMessage = Loc.s(
                                "Davetiye iptali bitti: $okCount/${list.size} geri alındı.",
                                "Withdraw finished: $okCount/${list.size} withdrawn."
                            )
                            if (failCount > 0) {
                                withdrawWarningMsg = Loc.s(
                                    "$okCount davetiye geri alındı, $failCount başarısız.\n$lastErr",
                                    "$okCount withdrawn, $failCount failed.\n$lastErr"
                                )
                            }
                        } catch (_: CancellationException) {
                        } finally {
                            vm.isWithdrawQueueRunning = false
                        }
                    }
                }) { Text(Loc.s("Geri Al", "Withdraw"), color = Color(0xFFDC2626)) }
            },
            dismissButton = {
                TextButton(onClick = { pendingWithdrawTargets = null }) { Text(Loc.s("İptal", "Cancel")) }
            }
        )
    }

    withdrawWarningMsg?.let { msg ->
        AlertDialog(
            onDismissRequest = { withdrawWarningMsg = null },
            title = { Text(Loc.s("Davetiye İptali Doğrulanamadı", "Withdrawal Not Verified")) },
            text = { Text(msg) },
            confirmButton = {
                TextButton(onClick = { withdrawWarningMsg = null }) { Text(Loc.s("Tamam", "OK")) }
            }
        )
    }
}

@Composable
private fun ConnectionRow(
    item: ConnectionItem,
    isEn: Boolean,
    checked: Boolean,
    isActive: Boolean,
    avatarTick: Int,
    vm: MainViewModel,
    onToggleCheck: () -> Unit,
    onRowClick: () -> Unit
) {
    var bmp by remember(item.key, avatarTick) { mutableStateOf<Bitmap?>(vm.avatarCache.getMemoryBitmap(item.key)) }
    LaunchedEffect(item.key, avatarTick) {
        if (bmp == null && item.status != ConnectionStatus.REMOVED && vm.avatarCache.hasCachedPhoto(item.key)) {
            bmp = vm.avatarCache.loadFromDisk(item.key)
        }
    }

    val bg = if (isActive) Color(0xFFEFF6FF) else Color.Transparent
    Row(
        modifier = Modifier
            .fillMaxWidth()
            .background(bg)
            .clickable { onRowClick() }
            .padding(horizontal = 6.dp, vertical = 6.dp),
        verticalAlignment = Alignment.CenterVertically
    ) {
        Checkbox(checked = checked, onCheckedChange = { onToggleCheck() }, modifier = Modifier.size(28.dp))
        Spacer(Modifier.width(6.dp))

        // Lazy circular avatar or initials badge
        Box(
            modifier = Modifier
                .size(34.dp)
                .clip(CircleShape)
                .background(Color(0xFFDBEAFE)),
            contentAlignment = Alignment.Center
        ) {
            val loaded = bmp
            if (loaded != null) {
                Image(
                    bitmap = loaded.asImageBitmap(),
                    contentDescription = null,
                    contentScale = ContentScale.Crop,
                    modifier = Modifier.fillMaxSize()
                )
            } else {
                Text(item.initials, fontSize = 12.sp, fontWeight = FontWeight.Bold, color = Color(0xFF1E40AF))
            }
        }

        Spacer(Modifier.width(8.dp))

        Column(modifier = Modifier.weight(1.4f)) {
            Text(item.fullName, fontSize = 13.sp, fontWeight = FontWeight.SemiBold, maxLines = 1, overflow = TextOverflow.Ellipsis)
            val sub = item.headline.ifBlank { item.connectedOnRaw }
            Text(sub, fontSize = 11.sp, color = Color(0xFF6B7280), maxLines = 1, overflow = TextOverflow.Ellipsis)
        }

        Column(modifier = Modifier.weight(1f).padding(horizontal = 4.dp)) {
            Text(
                text = item.location.ifBlank { item.groupName.ifBlank { "—" } },
                fontSize = 11.5.sp,
                color = Color(0xFF374151),
                maxLines = 1,
                overflow = TextOverflow.Ellipsis
            )
            Text(
                text = item.interactionSummary(isEn),
                fontSize = 11.sp,
                color = if (item.hasInteraction) Color(0xFF0F766E) else Color(0xFF9CA3AF),
                maxLines = 1,
                overflow = TextOverflow.Ellipsis
            )
        }

        val statusColor = when (item.status) {
            ConnectionStatus.KEEP -> Color(0xFF057642)
            ConnectionStatus.REVIEW -> Color(0xFFD97706)
            ConnectionStatus.REMOVE -> Color(0xFFCC1016)
            ConnectionStatus.REMOVED -> Color(0xFF6D28D9)
            ConnectionStatus.UNMARKED -> Color(0xFF6B7280)
        }
        Text(
            text = item.status.label(isEn),
            fontSize = 11.5.sp,
            fontWeight = FontWeight.SemiBold,
            color = statusColor,
            modifier = Modifier.width(74.dp),
            maxLines = 1,
            overflow = TextOverflow.Ellipsis
        )
    }
}

@Composable
private fun StatCard(label: String, count: Int, accent: Color, modifier: Modifier, onClick: () -> Unit) {
    Surface(
        shape = RoundedCornerShape(6.dp),
        color = Color.White,
        modifier = modifier.clickable { onClick() }
    ) {
        Column(modifier = Modifier.padding(horizontal = 10.dp, vertical = 6.dp)) {
            Text(label, fontSize = 11.sp, color = Color(0xFF666666), maxLines = 1)
            Text("%,d".format(count), fontSize = 16.sp, fontWeight = FontWeight.Bold, color = accent)
        }
    }
}

@Composable
private fun CompactBtn(
    text: String,
    bg: Color,
    modifier: Modifier = Modifier,
    fg: Color = Color.White,
    onClick: () -> Unit
) {
    Button(
        onClick = onClick,
        colors = ButtonDefaults.buttonColors(containerColor = bg, contentColor = fg),
        shape = RoundedCornerShape(5.dp),
        contentPadding = PaddingValues(horizontal = 10.dp, vertical = 4.dp),
        modifier = modifier.height(32.dp)
    ) {
        Text(text, fontSize = 11.5.sp, fontWeight = FontWeight.SemiBold, maxLines = 1, overflow = TextOverflow.Ellipsis)
    }
}

@Composable
private fun FilterDropdown(
    label: String,
    items: List<String>,
    selectedIndex: Int,
    onSelect: (Int) -> Unit
) {
    var expanded by remember { mutableStateOf(false) }
    val safeIdx = selectedIndex.coerceIn(0, (items.size - 1).coerceAtLeast(0))
    Column(modifier = Modifier.fillMaxWidth()) {
        Text(label, fontSize = 11.sp, color = Color(0xFF4B5563))
        Box(
            modifier = Modifier
                .fillMaxWidth()
                .padding(top = 2.dp)
                .border(1.dp, Color(0xFFD1D5DB), RoundedCornerShape(5.dp))
                .clickable { expanded = true }
                .padding(horizontal = 8.dp, vertical = 7.dp)
        ) {
            Text(
                text = items.getOrElse(safeIdx) { "" },
                fontSize = 12.sp,
                maxLines = 1,
                overflow = TextOverflow.Ellipsis
            )
            DropdownMenu(expanded = expanded, onDismissRequest = { expanded = false }) {
                items.forEachIndexed { idx, value ->
                    DropdownMenuItem(
                        text = { Text(value, fontSize = 12.sp) },
                        onClick = {
                            expanded = false
                            onSelect(idx)
                        }
                    )
                }
            }
        }
    }
}

private suspend fun evalJsSuspend(wv: WebView, script: String): String =
    suspendCancellableCoroutine { cont ->
        wv.evaluateJavascript(script) { raw ->
            if (cont.isActive) cont.resume(unquoteJsString(raw) ?: "")
        }
    }

private fun unquoteJsString(raw: String?): String? {
    if (raw.isNullOrBlank() || raw == "null") return null
    return runCatching {
        val parsed = JSONTokener(raw).nextValue()
        parsed as? String
    }.getOrNull()
}
