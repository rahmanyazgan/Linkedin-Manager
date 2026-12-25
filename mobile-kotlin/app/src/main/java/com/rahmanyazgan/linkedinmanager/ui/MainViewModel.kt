package com.rahmanyazgan.linkedinmanager.ui

import android.app.Application
import android.net.Uri
import android.provider.OpenableColumns
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateListOf
import androidx.compose.runtime.mutableStateMapOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import androidx.lifecycle.AndroidViewModel
import androidx.lifecycle.viewModelScope
import com.rahmanyazgan.linkedinmanager.data.AvatarCache
import com.rahmanyazgan.linkedinmanager.data.ConnectionItem
import com.rahmanyazgan.linkedinmanager.data.ConnectionStatus
import com.rahmanyazgan.linkedinmanager.data.ConnectionsDbHelper
import com.rahmanyazgan.linkedinmanager.data.CsvParser
import com.rahmanyazgan.linkedinmanager.data.FilterResult
import com.rahmanyazgan.linkedinmanager.data.FilterState
import com.rahmanyazgan.linkedinmanager.data.InteractionStats
import com.rahmanyazgan.linkedinmanager.data.InvitationItem
import com.rahmanyazgan.linkedinmanager.data.InvitationStatus
import com.rahmanyazgan.linkedinmanager.data.Loc
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import java.time.LocalDateTime
import java.time.format.DateTimeFormatter

class MainViewModel(app: Application) : AndroidViewModel(app) {
    private val db = ConnectionsDbHelper(app)
    val avatarCache = AvatarCache(app)

    var allItems: List<ConnectionItem> = emptyList()
        private set

    var filterState by mutableStateOf(FilterState())
        private set

    var filterResult by mutableStateOf(FilterResult())
        private set

    var isEn by mutableStateOf(Loc.isEn)
        private set

    var years by mutableStateOf(listOf<String>())
        private set
    var groups by mutableStateOf(listOf<String>())
        private set
    var locations by mutableStateOf(listOf<String>())
        private set

    var autoPreview by mutableStateOf(true)
    var autoDetectRemoved by mutableStateOf(false)
    var queueLimit by mutableIntStateOf(25)
    var delayMinSec by mutableIntStateOf(5)
    var delayMaxSec by mutableIntStateOf(9)

    var statusMessage by mutableStateOf("")
    var activePreviewItem by mutableStateOf<ConnectionItem?>(null)
    var isQueueRunning by mutableStateOf(false)
    var isLoading by mutableStateOf(true)

    var showingInvitationsTab by mutableStateOf(false)
    var allInvitations by mutableStateOf<List<InvitationItem>>(emptyList())
        private set
    var filteredInvitations by mutableStateOf<List<InvitationItem>>(emptyList())
        private set
    var invFilterIndex by mutableIntStateOf(0)
    var activeInvitation by mutableStateOf<InvitationItem?>(null)
    val selectedInvKeys = mutableStateMapOf<String, Boolean>()
    var isInvSyncRunning by mutableStateOf(false)
    var invSyncCount by mutableIntStateOf(0)
    var isWithdrawQueueRunning by mutableStateOf(false)
    val pendingSentCount: Int get() = allInvitations.count { it.isPendingSent }

    val selectedKeys = mutableStateMapOf<String, Boolean>()
    var avatarRefreshTick by mutableIntStateOf(0)
        private set

    private val undoStack = mutableStateListOf<List<ConnectionItem>>()
    private var filterJob: Job? = null
    private val removedAtFmt = DateTimeFormatter.ofPattern("dd.MM.yyyy HH:mm")

    init {
        Loc.init(app)
        isEn = Loc.isEn
        statusMessage = Loc.s("Veritabanı yükleniyor...", "Loading database...")
        viewModelScope.launch {
            avatarCache.warmupIndex()
            reloadAll(resetFilters = true)
            isLoading = false
        }
    }

    fun toggleLanguage() {
        isEn = Loc.toggle(getApplication())
        statusMessage = Loc.s("Dil Türkçe olarak ayarlandı.", "Language switched to English.")
    }

    suspend fun reloadAll(resetFilters: Boolean = false) {
        val items = db.loadAll()
        val (yList, gList, lList, removedKeys) = withContext(Dispatchers.Default) {
            val ySet = HashSet<String>()
            val gSet = HashSet<String>()
            val lSet = HashSet<String>()
            val remKeys = ArrayList<String>()
            for (it in items) {
                if (it.connectedYear.isNotEmpty()) ySet.add(it.connectedYear)
                if (it.groupName.isNotBlank()) gSet.add(it.groupName)
                if (it.location.isNotBlank()) lSet.add(it.location)
                if (it.status == ConnectionStatus.REMOVED) remKeys.add(it.key)
            }
            Quad(
                ySet.sortedDescending(),
                gSet.sortedBy { it.lowercase() },
                lSet.sortedBy { it.lowercase() },
                remKeys
            )
        }

        if (removedKeys.isNotEmpty()) {
            viewModelScope.launch(Dispatchers.IO) { avatarCache.deletePhotos(removedKeys) }
        }

        allItems = items
        years = yList
        groups = gList
        locations = lList
        if (resetFilters) filterState = FilterState()
        selectedKeys.clear()
        applyFilterImmediate()
        reloadInvitations()
        statusMessage = if (items.isEmpty()) {
            Loc.s("Henüz kayıt yok. 'CSV İçe Aktar' ile Connections.csv yükleyin.", "No records yet. Use 'Import CSV' to load Connections.csv.")
        } else {
            Loc.s("Hazır (${items.size} bağlantı).", "Ready (${items.size} connections).")
        }
    }

    fun updateFilter(debounce: Boolean = false, transform: (FilterState) -> FilterState) {
        filterState = transform(filterState)
        filterJob?.cancel()
        filterJob = viewModelScope.launch {
            if (debounce) delay(180)
            if (showingInvitationsTab) applyInvitationsFilter() else applyFilterImmediate()
        }
    }

    suspend fun reloadInvitations() {
        val connectedSlugs = withContext(Dispatchers.Default) {
            allItems.asSequence()
                .filter { it.status != ConnectionStatus.REMOVED && it.url.isNotBlank() }
                .map { CsvParser.normalizeProfileSlug(it.url) }
                .filter { it.isNotEmpty() }
                .toHashSet()
        }
        val raw = db.loadInvitations()
        allInvitations = raw.map { inv ->
            val slug = CsvParser.normalizeProfileSlug(inv.profileUrl)
            inv.copy(isConnected = slug.isNotEmpty() && slug in connectedSlugs)
        }
        applyInvitationsFilter()
    }

    fun setInvFilter(idx: Int) {
        invFilterIndex = idx
        applyInvitationsFilter()
    }

    fun applyInvitationsFilter() {
        val q = filterState.query.trim()
        filteredInvitations = allInvitations.filter { inv ->
            val matchesMode = when (invFilterIndex) {
                0 -> inv.isPendingSent
                1 -> inv.isOutgoing
                2 -> !inv.isOutgoing
                3 -> inv.status == InvitationStatus.WITHDRAWN
                else -> true
            }
            matchesMode && (q.isEmpty() ||
                inv.personName.contains(q, true) ||
                inv.message.contains(q, true) ||
                inv.sentAtRaw.contains(q, true))
        }
    }

    fun toggleInvSelect(key: String) {
        if (selectedInvKeys[key] == true) selectedInvKeys.remove(key) else selectedInvKeys[key] = true
    }

    fun toggleInvSelectAllVisible() {
        val visible = filteredInvitations
        val allChecked = visible.isNotEmpty() && visible.all { selectedInvKeys[it.key] == true }
        selectedInvKeys.clear()
        if (!allChecked) visible.forEach { selectedInvKeys[it.key] = true }
    }

    fun getSelectedPendingInvitations(): List<InvitationItem> {
        val limit = queueLimit.coerceIn(1, 100)
        val checked = filteredInvitations.filter { selectedInvKeys[it.key] == true && it.isOutgoing && it.status == InvitationStatus.PENDING }.take(limit)
        if (checked.isNotEmpty()) return checked
        return activeInvitation?.takeIf { it.isOutgoing && it.status == InvitationStatus.PENDING }?.let { listOf(it) } ?: emptyList()
    }

    fun importInvitations(uri: Uri) {
        viewModelScope.launch {
            statusMessage = Loc.s("Davetiyeler içe aktarılıyor...", "Importing invitations...")
            val result = withContext(Dispatchers.IO) {
                val bytes = getApplication<Application>().contentResolver.openInputStream(uri)?.use { it.readBytes() }
                    ?: return@withContext null
                val parsed = CsvParser.parseInvitations(bytes)
                if (parsed.isEmpty()) 0 to 0 else db.importInvitations(parsed)
            }
            if (result != null) {
                reloadInvitations()
                showingInvitationsTab = true
                statusMessage = Loc.s(
                    "${result.first} yeni davetiye eklendi, ${result.second} güncellendi.",
                    "${result.first} new invitations imported, ${result.second} updated."
                )
            }
        }
    }

    suspend fun saveLiveSentInvitations(live: List<InvitationItem>, photoUrls: Map<String, String>) {
        val (added, closed) = db.syncLiveSentInvitations(live)
        reloadInvitations()
        invFilterIndex = 0
        applyInvitationsFilter()
        if (photoUrls.isNotEmpty()) {
            var done = 0
            val total = photoUrls.size
            for ((k, url) in photoUrls) {
                avatarCache.downloadAndCache(k, url)
                done++
                if (done % 10 == 0 || done == total) {
                    avatarRefreshTick++
                    statusMessage = Loc.s("Fotolar indiriliyor ($done/$total)...", "Caching photos ($done/$total)...")
                }
            }
        }
        statusMessage = Loc.s(
            "${live.size} bekleyen davetiye bulundu ($added yeni, ${photoUrls.size} foto, $closed kapatıldı).",
            "${live.size} pending invitations found ($added new, ${photoUrls.size} photos, $closed closed)."
        )
    }

    fun cacheInvitationPhoto(key: String, photoUrl: String) {
        if (photoUrl.isBlank()) return
        viewModelScope.launch {
            if (avatarCache.downloadAndCache(key, photoUrl) != null) avatarRefreshTick++
        }
    }

    suspend fun markInvitationWithdrawn(key: String) {
        db.updateInvitationStatus(listOf(key), InvitationStatus.WITHDRAWN)
        allInvitations = allInvitations.map { if (it.key == key) it.copy(status = InvitationStatus.WITHDRAWN) else it }
        selectedInvKeys.remove(key)
        applyInvitationsFilter()
    }

    fun resetFilters() {
        filterState = FilterState()
        selectedKeys.clear()
        filterJob?.cancel()
        viewModelScope.launch { applyFilterImmediate() }
        statusMessage = Loc.s("Filtreler sıfırlandı.", "Filters reset.")
    }

    private suspend fun applyFilterImmediate() {
        val snapshot = filterState
        val src = allItems
        val res = withContext(Dispatchers.Default) { computeFilter(src, snapshot) }
        filterResult = res
    }

    private fun computeFilter(items: List<ConnectionItem>, f: FilterState): FilterResult {
        var active = 0
        var removed = 0
        var keep = 0
        var review = 0
        var remove = 0

        val filterStatus = !f.showingRemovedTab && f.statusIndex > 0
        val targetStatus = when (f.statusIndex) {
            1 -> ConnectionStatus.UNMARKED
            2 -> ConnectionStatus.KEEP
            3 -> ConnectionStatus.REVIEW
            4 -> ConnectionStatus.REMOVE
            else -> ConnectionStatus.UNMARKED
        }
        val filterYear = f.yearIndex > 0 && f.year.isNotEmpty()
        val filterNoGroup = f.groupIndex == 1
        val filterNamedGroup = f.groupIndex > 1 && f.group.isNotEmpty()
        val filterNoLoc = f.locationIndex == 1
        val filterNamedLoc = f.locationIndex > 1 && f.location.isNotEmpty()
        val filterInteraction = f.interactionIndex > 0
        val q = f.query.trim()
        val hasQuery = q.isNotEmpty()

        val fastAllActive = !f.showingRemovedTab && !filterStatus && !filterYear &&
            !filterNoGroup && !filterNamedGroup && !filterNoLoc && !filterNamedLoc &&
            !filterInteraction && !hasQuery

        val out = ArrayList<ConnectionItem>(if (fastAllActive) items.size else 512)
        for (item in items) {
            val st = item.status
            if (st == ConnectionStatus.REMOVED) {
                removed++
                if (fastAllActive) continue
            } else {
                active++
                when (st) {
                    ConnectionStatus.KEEP -> keep++
                    ConnectionStatus.REVIEW -> review++
                    ConnectionStatus.REMOVE -> remove++
                    else -> {}
                }
                if (fastAllActive) {
                    out.add(item)
                    continue
                }
            }

            if (f.showingRemovedTab) {
                if (st != ConnectionStatus.REMOVED) continue
            } else {
                if (st == ConnectionStatus.REMOVED) continue
                if (filterStatus && st != targetStatus) continue
            }

            if (filterYear && item.connectedYear != f.year) continue
            if (filterNoGroup && item.groupName.isNotBlank()) continue
            if (filterNamedGroup && !item.groupName.equals(f.group, ignoreCase = true)) continue
            if (filterNoLoc && item.location.isNotBlank()) continue
            if (filterNamedLoc && !item.location.equals(f.location, ignoreCase = true)) continue
            if (filterInteraction && !matchesInteraction(item, f.interactionIndex)) continue
            if (hasQuery && !matchesQuery(item, q)) continue

            out.add(item)
        }
        return FilterResult(out, active, removed, keep, review, remove)
    }

    private fun matchesInteraction(item: ConnectionItem, idx: Int): Boolean = when (idx) {
        1 -> item.hasInteraction
        2 -> item.messageCount > 0
        3 -> item.endorsementCount > 0
        4 -> !item.hasInteraction
        5 -> item.invitationDirection == "Beni Ekledi"
        6 -> item.invitationDirection == "Ben Ekledim"
        else -> true
    }

    private fun matchesQuery(item: ConnectionItem, q: String): Boolean =
        item.fullName.contains(q, true) ||
            item.headline.contains(q, true) ||
            item.location.contains(q, true) ||
            item.groupName.contains(q, true) ||
            item.note.contains(q, true) ||
            item.connectedOnRaw.contains(q, true)

    fun toggleSelect(key: String) {
        if (selectedKeys[key] == true) selectedKeys.remove(key) else selectedKeys[key] = true
    }

    fun toggleSelectAllVisible() {
        val visible = filterResult.filtered
        val allChecked = visible.isNotEmpty() && visible.all { selectedKeys[it.key] == true }
        selectedKeys.clear()
        if (!allChecked) {
            visible.forEach { selectedKeys[it.key] = true }
        }
    }

    fun getTargetItems(): List<ConnectionItem> {
        if (selectedKeys.isNotEmpty()) {
            return filterResult.filtered.filter { selectedKeys[it.key] == true }
        }
        return activePreviewItem?.let { listOf(it) } ?: emptyList()
    }

    private fun pushUndo(before: List<ConnectionItem>) {
        if (before.isEmpty()) return
        undoStack.add(before)
        if (undoStack.size > 20) undoStack.removeAt(0)
    }

    fun canUndo(): Boolean = undoStack.isNotEmpty()

    fun undo() {
        if (undoStack.isEmpty()) return
        val prev = undoStack.removeAt(undoStack.lastIndex)
        val byKey = prev.associateBy { it.key }
        viewModelScope.launch {
            allItems = allItems.map { byKey[it.key] ?: it }
            db.updateItems(prev)
            refreshDynamicLists()
            applyFilterImmediate()
            statusMessage = Loc.s("Son işlem geri alındı (${prev.size} kişi).", "Undone (${prev.size} items).")
        }
    }

    fun setStatusForSelected(status: ConnectionStatus) {
        val targets = getTargetItems()
        if (targets.isEmpty()) {
            statusMessage = Loc.s("Önce kişi seçin.", "Select at least one person first.")
            return
        }
        pushUndo(targets)
        val targetKeys = targets.map { it.key }.toSet()
        val now = if (status == ConnectionStatus.REMOVED) LocalDateTime.now().format(removedAtFmt) else ""
        viewModelScope.launch {
            val updated = ArrayList<ConnectionItem>(targets.size)
            allItems = allItems.map { item ->
                if (item.key in targetKeys) {
                    item.copy(status = status, removedAt = now).also { updated.add(it) }
                } else item
            }
            selectedKeys.clear()
            db.updateItems(updated)
            if (status == ConnectionStatus.REMOVED) {
                withContext(Dispatchers.IO) { avatarCache.deletePhotos(targetKeys) }
                avatarRefreshTick++
            }
            applyFilterImmediate()
            statusMessage = Loc.s(
                "${updated.size} kişi '${status.label(false)}' olarak güncellendi.",
                "Updated ${updated.size} connections to '${status.label(true)}'."
            )
        }
    }

    fun assignGroup(group: String) {
        val targets = getTargetItems()
        if (targets.isEmpty()) return
        pushUndo(targets)
        val g = group.trim()
        val keys = targets.map { it.key }.toSet()
        viewModelScope.launch {
            val updated = ArrayList<ConnectionItem>(targets.size)
            allItems = allItems.map { item ->
                if (item.key in keys) item.copy(groupName = g).also { updated.add(it) } else item
            }
            selectedKeys.clear()
            db.updateItems(updated)
            refreshDynamicLists()
            applyFilterImmediate()
            statusMessage = Loc.s("${updated.size} kişiye grup atandı.", "Assigned group to ${updated.size} people.")
        }
    }

    fun assignNote(note: String) {
        val targets = getTargetItems()
        if (targets.isEmpty()) return
        pushUndo(targets)
        val n = note.trim()
        val keys = targets.map { it.key }.toSet()
        viewModelScope.launch {
            val updated = ArrayList<ConnectionItem>(targets.size)
            allItems = allItems.map { item ->
                if (item.key in keys) item.copy(note = n).also { updated.add(it) } else item
            }
            selectedKeys.clear()
            db.updateItems(updated)
            applyFilterImmediate()
            statusMessage = Loc.s("${updated.size} kişiye not eklendi.", "Added note to ${updated.size} people.")
        }
    }

    fun deleteSelectedPermanently() {
        val targets = getTargetItems()
        if (targets.isEmpty()) return
        val keys = targets.map { it.key }
        val keySet = keys.toSet()
        viewModelScope.launch {
            db.deleteKeys(keys)
            withContext(Dispatchers.IO) { avatarCache.deletePhotos(keys) }
            allItems = allItems.filterNot { it.key in keySet }
            if (activePreviewItem?.key in keySet) activePreviewItem = null
            selectedKeys.clear()
            refreshDynamicLists()
            applyFilterImmediate()
            avatarRefreshTick++
            statusMessage = Loc.s("${keys.size} kişi DB'den kalıcı silindi.", "Permanently deleted ${keys.size} records.")
        }
    }

    fun markRemovedFromWebView(key: String) {
        val now = LocalDateTime.now().format(removedAtFmt)
        viewModelScope.launch {
            var updated: ConnectionItem? = null
            allItems = allItems.map { item ->
                if (item.key == key) {
                    item.copy(status = ConnectionStatus.REMOVED, removedAt = now).also { updated = it }
                } else item
            }
            updated?.let {
                db.updateItems(listOf(it))
                withContext(Dispatchers.IO) { avatarCache.deletePhoto(it.key) }
                avatarRefreshTick++
                applyFilterImmediate()
                statusMessage = Loc.s("Bağlantı kaldırıldı: ${it.fullName}", "Removed connection: ${it.fullName}")
            }
        }
    }

    fun applyProfileMetadata(key: String, photoUrl: String, location: String, headline: String, notConnected: Boolean) {
        viewModelScope.launch {
            val target = allItems.firstOrNull { it.key == key } ?: return@launch
            var changed = false
            var newLoc = target.location
            var newHead = target.headline
            var newStatus = target.status
            var newRemovedAt = target.removedAt

            if (location.isNotBlank() && location != newLoc) {
                newLoc = location; changed = true
            }
            if (headline.isNotBlank() && headline != newHead) {
                newHead = headline; changed = true
            }
            if (notConnected && autoDetectRemoved && newStatus != ConnectionStatus.REMOVED) {
                newStatus = ConnectionStatus.REMOVED
                newRemovedAt = LocalDateTime.now().format(removedAtFmt)
                changed = true
            }

            if (changed) {
                val updated = target.copy(
                    location = newLoc,
                    headline = newHead,
                    status = newStatus,
                    removedAt = newRemovedAt
                )
                allItems = allItems.map { if (it.key == key) updated else it }
                db.updateItems(listOf(updated))
                if (newStatus == ConnectionStatus.REMOVED) {
                    withContext(Dispatchers.IO) { avatarCache.deletePhoto(key) }
                    avatarRefreshTick++
                    statusMessage = Loc.s(
                        "Bağlantı kesilmiş tespit edildi → Kaldırılanlar'a taşındı: ${updated.fullName}",
                        "Detected disconnected → moved to Removed: ${updated.fullName}"
                    )
                }
                refreshDynamicLists()
                applyFilterImmediate()
            }

            if (photoUrl.isNotBlank() && newStatus != ConnectionStatus.REMOVED) {
                val bmp = avatarCache.downloadAndCache(key, photoUrl)
                if (bmp != null) avatarRefreshTick++
            }
        }
    }

    fun importConnectionsCsv(uri: Uri) {
        viewModelScope.launch {
            statusMessage = Loc.s("Connections.csv içe aktarılıyor...", "Importing Connections.csv...")
            val result = withContext(Dispatchers.IO) {
                getApplication<Application>().contentResolver.openInputStream(uri)?.use { stream ->
                    val parsed = CsvParser.parseConnectionsCsv(stream)
                    db.importConnections(parsed)
                }
            }
            if (result != null) {
                reloadAll(resetFilters = true)
                statusMessage = Loc.s(
                    "CSV aktarıldı: ${result.first} yeni, ${result.second} mevcut.",
                    "CSV imported: ${result.first} added, ${result.second} existing."
                )
            }
        }
    }

    fun importInteractionCsvs(uris: List<Uri>) {
        if (uris.isEmpty()) return
        viewModelScope.launch {
            statusMessage = Loc.s("Etkileşim CSV dosyaları işleniyor...", "Processing interaction CSV files...")
            val matched = withContext(Dispatchers.IO) {
                val cr = getApplication<Application>().contentResolver
                val map = HashMap<String, InteractionStats>()
                for (uri in uris) {
                    val name = queryDisplayName(uri) ?: "file.csv"
                    cr.openInputStream(uri)?.use { CsvParser.parseInteractionCsv(name, it, map) }
                }
                db.applyInteractions(map)
            }
            reloadAll(resetFilters = false)
            statusMessage = Loc.s(
                "Etkileşim verileri işlendi: $matched bağlantı eşleşti.",
                "Interactions imported: $matched connections matched."
            )
        }
    }

    fun exportCsv(uri: Uri, fullBackup: Boolean) {
        viewModelScope.launch {
            val src = allItems
            val en = isEn
            val csvText = withContext(Dispatchers.Default) {
                if (fullBackup) CsvParser.buildAllConnectionsCsv(src, en)
                else CsvParser.buildRemoveQueueCsv(src)
            }
            withContext(Dispatchers.IO) {
                getApplication<Application>().contentResolver.openOutputStream(uri)?.use { out ->
                    out.write(csvText.toByteArray(Charsets.UTF_8))
                }
            }
            statusMessage = Loc.s("CSV dışa aktarıldı.", "CSV exported successfully.")
        }
    }

    private fun queryDisplayName(uri: Uri): String? {
        return getApplication<Application>().contentResolver
            .query(uri, arrayOf(OpenableColumns.DISPLAY_NAME), null, null, null)?.use { c ->
                if (c.moveToFirst()) c.getString(0) else null
            }
    }

    private suspend fun refreshDynamicLists() {
        val src = allItems
        val (gList, lList) = withContext(Dispatchers.Default) {
            val gSet = HashSet<String>()
            val lSet = HashSet<String>()
            for (it in src) {
                if (it.groupName.isNotBlank()) gSet.add(it.groupName)
                if (it.location.isNotBlank()) lSet.add(it.location)
            }
            gSet.sortedBy { it.lowercase() } to lSet.sortedBy { it.lowercase() }
        }
        groups = gList
        locations = lList
    }

    private data class Quad<A, B, C, D>(val a: A, val b: B, val c: C, val d: D)
}
