package com.rahmanyazgan.linkedinmanager.data

enum class ConnectionStatus(val code: Int) {
    UNMARKED(0),
    KEEP(1),
    REVIEW(2),
    REMOVE(3),
    REMOVED(4);

    fun label(isEn: Boolean): String = when (this) {
        KEEP -> if (isEn) "Keep" else "Kalsın"
        REVIEW -> if (isEn) "Review" else "İncele"
        REMOVE -> if (isEn) "To Remove" else "Silinecek"
        REMOVED -> if (isEn) "Removed" else "Kaldırıldı"
        UNMARKED -> if (isEn) "Unmarked" else "İşaretsiz"
    }

    companion object {
        fun fromCode(code: Int): ConnectionStatus = entries.firstOrNull { it.code == code } ?: UNMARKED
    }
}

data class ConnectionItem(
    val key: String,
    val rowIndex: Int,
    val firstName: String,
    val lastName: String,
    val url: String,
    val company: String = "",
    val position: String = "",
    val connectedOnRaw: String = "",
    val connectedYear: String = "",
    val connectedEpochDay: Long = 0L,
    val status: ConnectionStatus = ConnectionStatus.UNMARKED,
    val groupName: String = "",
    val note: String = "",
    val location: String = "",
    val headline: String = "",
    val removedAt: String = "",
    val messageCount: Int = 0,
    val lastMessageDate: String = "",
    val endorsementCount: Int = 0,
    val invitationDirection: String = ""
) {
    val fullName: String = "$firstName $lastName".trim()

    val initials: String = buildString {
        if (firstName.isNotEmpty()) append(firstName[0].uppercaseChar())
        if (lastName.isNotEmpty()) append(lastName[0].uppercaseChar())
        if (isEmpty()) append('?')
    }

    val hasInteraction: Boolean = messageCount > 0 || endorsementCount > 0

    val interactionScore: Int = (messageCount * 10) + (endorsementCount * 5) + when (invitationDirection) {
        "Ben Ekledim" -> 2
        "Beni Ekledi" -> 1
        else -> 0
    }

    fun interactionSummary(isEn: Boolean): String {
        val inv = when (invitationDirection) {
            "Ben Ekledim" -> if (isEn) "Sent by Me" else "Ben Ekledim"
            "Beni Ekledi" -> if (isEn) "Incoming" else "Beni Ekledi"
            else -> ""
        }
        if (messageCount == 0 && endorsementCount == 0) return inv.ifEmpty { "—" }
        val parts = ArrayList<String>(3)
        if (messageCount > 0) parts.add(if (isEn) "$messageCount msg" else "$messageCount msj")
        if (endorsementCount > 0) parts.add(if (isEn) "$endorsementCount end." else "$endorsementCount onay")
        if (inv.isNotEmpty()) parts.add(inv)
        return parts.joinToString(" · ")
    }
}

data class FilterState(
    val showingRemovedTab: Boolean = false,
    val statusIndex: Int = 0,
    val yearIndex: Int = 0,
    val year: String = "",
    val groupIndex: Int = 0,
    val group: String = "",
    val locationIndex: Int = 0,
    val location: String = "",
    val interactionIndex: Int = 0,
    val query: String = ""
)

data class FilterResult(
    val filtered: List<ConnectionItem> = emptyList(),
    val active: Int = 0,
    val removed: Int = 0,
    val keep: Int = 0,
    val review: Int = 0,
    val remove: Int = 0
)

enum class InvitationStatus(val code: Int) {
    PENDING(0),
    WITHDRAWN(1),
    CLOSED(2); // no longer listed on LinkedIn's Sent page (accepted, declined or expired)

    companion object {
        fun fromCode(code: Int): InvitationStatus = entries.firstOrNull { it.code == code } ?: PENDING
    }
}

data class InvitationItem(
    val key: String,
    val direction: String, // "OUTGOING" or "INCOMING"
    val personName: String,
    val profileUrl: String,
    val sentAtRaw: String = "",
    val sentTicks: Long = 0L,
    val message: String = "",
    val status: InvitationStatus = InvitationStatus.PENDING,
    val isConnected: Boolean = false
) {
    val isOutgoing: Boolean get() = direction.equals("OUTGOING", ignoreCase = true)
    val isPendingSent: Boolean get() = isOutgoing && !isConnected && status == InvitationStatus.PENDING

    val initials: String get() {
        val parts = personName.trim().split(Regex("\\s+")).filter { it.isNotEmpty() }
        if (parts.isEmpty()) return "?"
        if (parts.size == 1) return parts[0].first().uppercaseChar().toString()
        return "${parts.first().first().uppercaseChar()}${parts.last().first().uppercaseChar()}"
    }

    fun directionLabel(): String = if (isOutgoing) Loc.s("Gönderilen", "Sent") else Loc.s("Alınan", "Received")

    fun statusLabel(): String = when {
        status == InvitationStatus.WITHDRAWN -> Loc.s("İptal Edildi", "Withdrawn")
        isConnected -> Loc.s("Bağlantı Oldu", "Connected")
        status == InvitationStatus.CLOSED -> Loc.s("Artık Beklemiyor", "No Longer Pending")
        else -> Loc.s("Bekliyor", "Pending")
    }
}

data class InteractionStats(
    var messageCount: Int = 0,
    var lastMessageDate: String = "",
    var endorsementCount: Int = 0,
    var invitationDirection: String = ""
)
