package com.rahmanyazgan.linkedinmanager.data

import java.io.InputStream
import java.net.URLDecoder
import java.time.LocalDate
import java.time.format.DateTimeFormatter
import java.util.Locale

object CsvParser {
    private val dateFormatter = DateTimeFormatter.ofPattern("dd MMM yyyy", Locale.ENGLISH)

    fun parseConnectedDate(raw: String): Pair<String, Long> {
        val trimmed = raw.trim()
        if (trimmed.isEmpty()) return "" to 0L
        return try {
            val dt = LocalDate.parse(trimmed, dateFormatter)
            dt.year.toString() to dt.toEpochDay()
        } catch (_: Exception) {
            val year = trimmed.takeLast(4).takeIf { it.all(Char::isDigit) } ?: ""
            year to 0L
        }
    }

    fun normalizeProfileSlug(url: String?): String {
        if (url.isNullOrBlank()) return ""
        var s = url.trim().trimEnd('/')
        val idx = s.indexOf("/in/", ignoreCase = true)
        if (idx >= 0) s = s.substring(idx + 4)
        val cut = s.indexOfAny(charArrayOf('?', '#'))
        if (cut >= 0) s = s.substring(0, cut)
        s = try {
            URLDecoder.decode(s, "UTF-8")
        } catch (_: Exception) {
            s
        }
        return s.trim().trim('/').lowercase(Locale.ROOT)
    }

    fun readCsvRecords(input: InputStream): List<List<String>> {
        val text = input.bufferedReader(Charsets.UTF_8).use { it.readText() }
        val records = ArrayList<List<String>>(1024)
        var row = ArrayList<String>(8)
        val cell = StringBuilder()
        var inQuotes = false
        var i = 0
        val len = text.length

        if (len > 0 && text[0] == '\uFEFF') i = 1

        while (i < len) {
            val c = text[i]
            if (inQuotes) {
                if (c == '"') {
                    if (i + 1 < len && text[i + 1] == '"') {
                        cell.append('"')
                        i++
                    } else {
                        inQuotes = false
                    }
                } else {
                    cell.append(c)
                }
            } else {
                when (c) {
                    '"' -> inQuotes = true
                    ',' -> {
                        row.add(cell.toString())
                        cell.setLength(0)
                    }
                    '\r' -> {
                        row.add(cell.toString())
                        cell.setLength(0)
                        if (row.any { it.isNotBlank() }) records.add(row)
                        row = ArrayList(8)
                        if (i + 1 < len && text[i + 1] == '\n') i++
                    }
                    '\n' -> {
                        row.add(cell.toString())
                        cell.setLength(0)
                        if (row.any { it.isNotBlank() }) records.add(row)
                        row = ArrayList(8)
                    }
                    else -> cell.append(c)
                }
            }
            i++
        }
        if (cell.isNotEmpty() || row.isNotEmpty()) {
            row.add(cell.toString())
            if (row.any { it.isNotBlank() }) records.add(row)
        }
        return records
    }

    fun parseConnectionsCsv(input: InputStream): List<ConnectionItem> {
        val records = readCsvRecords(input)
        val headerIdx = records.indexOfFirst { row ->
            row.isNotEmpty() && row[0].trim().equals("First Name", ignoreCase = true)
        }
        if (headerIdx < 0) return emptyList()

        val headers = records[headerIdx]
        val cFirst = findCol(headers, "First Name")
        val cLast = findCol(headers, "Last Name")
        val cUrl = findCol(headers, "URL")
        val cCompany = findCol(headers, "Company")
        val cPosition = findCol(headers, "Position")
        val cConnected = findCol(headers, "Connected On")

        val items = ArrayList<ConnectionItem>(records.size)
        var idx = 1
        for (r in (headerIdx + 1) until records.size) {
            val cols = records[r]
            val fn = getCol(cols, cFirst)
            val ln = getCol(cols, cLast)
            val url = getCol(cols, cUrl)
            if (fn.isBlank() && ln.isBlank() && url.isBlank()) continue

            val connRaw = getCol(cols, cConnected)
            val (year, epochDay) = parseConnectedDate(connRaw)
            val key = if (url.isNotBlank()) url.trim().lowercase(Locale.ROOT) else "row_${idx}_${fn}_${ln}"

            items.add(
                ConnectionItem(
                    key = key,
                    rowIndex = idx++,
                    firstName = fn,
                    lastName = ln,
                    url = url,
                    company = getCol(cols, cCompany),
                    position = getCol(cols, cPosition),
                    connectedOnRaw = connRaw,
                    connectedYear = year,
                    connectedEpochDay = epochDay
                )
            )
        }
        return items
    }

    fun parseInteractionCsv(fileName: String, input: InputStream, map: MutableMap<String, InteractionStats>) {
        val records = readCsvRecords(input)
        if (records.size <= 1) return
        val headers = records[0]
        val lowerName = fileName.lowercase(Locale.ROOT)

        when {
            lowerName.contains("message") -> {
                val cSender = findCol(headers, "SENDER PROFILE URL")
                val cRecips = findCol(headers, "RECIPIENT PROFILE URLS")
                val cDate = findCol(headers, "DATE")
                if (cSender < 0 && cRecips < 0) return

                val counts = HashMap<String, Int>()
                var validRows = 0
                val rowParticipants = ArrayList<Pair<Set<String>, String>>(records.size)
                for (i in 1 until records.size) {
                    val cols = records[i]
                    val slugs = LinkedHashSet<String>()
                    val senderSlug = normalizeProfileSlug(getCol(cols, cSender))
                    if (senderSlug.isNotEmpty()) slugs.add(senderSlug)
                    getCol(cols, cRecips).split(',').forEach { part ->
                        val s = normalizeProfileSlug(part)
                        if (s.isNotEmpty()) slugs.add(s)
                    }
                    if (slugs.isEmpty()) continue
                    validRows++
                    slugs.forEach { counts[it] = (counts[it] ?: 0) + 1 }
                    rowParticipants.add(slugs to getCol(cols, cDate))
                }
                val ownerSlug = counts.maxByOrNull { it.value }
                    ?.takeIf { validRows > 0 && it.value * 2 > validRows }?.key ?: ""

                for ((slugs, date) in rowParticipants) {
                    for (slug in slugs) {
                        if (slug == ownerSlug) continue
                        val st = map.getOrPut(slug) { InteractionStats() }
                        st.messageCount++
                        if (date.isNotEmpty() && date > st.lastMessageDate) st.lastMessageDate = date
                    }
                }
            }
            lowerName.contains("endorsement") -> {
                val cUrl = findCol(headers, "Endorsee Public Url").takeIf { it >= 0 }
                    ?: findCol(headers, "Endorser Public Url")
                if (cUrl < 0) return
                for (i in 1 until records.size) {
                    val slug = normalizeProfileSlug(getCol(records[i], cUrl))
                    if (slug.isEmpty()) continue
                    map.getOrPut(slug) { InteractionStats() }.endorsementCount++
                }
            }
            lowerName.contains("invitation") -> {
                val cDir = findCol(headers, "Direction")
                val cInviter = findCol(headers, "inviterProfileUrl")
                val cInvitee = findCol(headers, "inviteeProfileUrl")
                if (cDir < 0) return
                for (i in 1 until records.size) {
                    val cols = records[i]
                    val dir = getCol(cols, cDir).uppercase(Locale.ROOT)
                    if (dir == "OUTGOING") {
                        val slug = normalizeProfileSlug(getCol(cols, cInvitee))
                        if (slug.isNotEmpty()) map.getOrPut(slug) { InteractionStats() }.invitationDirection = "Ben Ekledim"
                    } else if (dir == "INCOMING") {
                        val slug = normalizeProfileSlug(getCol(cols, cInviter))
                        if (slug.isNotEmpty()) map.getOrPut(slug) { InteractionStats() }.invitationDirection = "Beni Ekledi"
                    }
                }
            }
        }
    }

    fun buildRemoveQueueCsv(items: List<ConnectionItem>): String = buildString {
        append("\uFEFFFirst Name,Last Name,URL,Connected On,Group,Note\n")
        for (item in items) {
            if (item.status == ConnectionStatus.REMOVE && item.url.isNotBlank()) {
                append(
                    listOf(item.firstName, item.lastName, item.url, item.connectedOnRaw, item.groupName, item.note)
                        .joinToString(",") { escapeCsv(it) }
                )
                append('\n')
            }
        }
    }

    fun buildAllConnectionsCsv(items: List<ConnectionItem>, isEn: Boolean): String = buildString {
        append("\uFEFFFirst Name,Last Name,URL,Location,Headline,Connected On,Status,Group,Note,Removed At,Messages,Endorsements,Invitation\n")
        for (item in items) {
            append(
                listOf(
                    item.firstName, item.lastName, item.url, item.location, item.headline,
                    item.connectedOnRaw, item.status.label(isEn), item.groupName, item.note,
                    item.removedAt, item.messageCount.toString(), item.endorsementCount.toString(),
                    item.invitationDirection
                ).joinToString(",") { escapeCsv(it) }
            )
            append('\n')
        }
    }

    private fun escapeCsv(v: String): String =
        if (v.contains(',') || v.contains('"') || v.contains('\n') || v.contains('\r')) {
            "\"${v.replace("\"", "\"\"")}\""
        } else v

    private fun findCol(headers: List<String>, name: String): Int =
        headers.indexOfFirst { it.trim().equals(name, ignoreCase = true) }

    private fun getCol(cols: List<String>, idx: Int): String =
        if (idx in cols.indices) cols[idx].trim() else ""
}
