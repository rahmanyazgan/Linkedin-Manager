package com.rahmanyazgan.linkedinmanager.data

import android.content.ContentValues
import android.content.Context
import android.database.sqlite.SQLiteDatabase
import android.database.sqlite.SQLiteOpenHelper
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext

class ConnectionsDbHelper(context: Context) :
    SQLiteOpenHelper(context, "connections.db", null, 2) {

    override fun onConfigure(db: SQLiteDatabase) {
        super.onConfigure(db)
        db.enableWriteAheadLogging()
    }

    override fun onCreate(db: SQLiteDatabase) {
        db.execSQL(
            """
            CREATE TABLE IF NOT EXISTS Connections (
                Key TEXT PRIMARY KEY,
                RowIndex INTEGER NOT NULL,
                FirstName TEXT NOT NULL DEFAULT '',
                LastName TEXT NOT NULL DEFAULT '',
                Url TEXT NOT NULL DEFAULT '',
                Company TEXT NOT NULL DEFAULT '',
                Position TEXT NOT NULL DEFAULT '',
                ConnectedOnRaw TEXT NOT NULL DEFAULT '',
                ConnectedYear TEXT NOT NULL DEFAULT '',
                ConnectedEpochDay INTEGER NOT NULL DEFAULT 0,
                Status INTEGER NOT NULL DEFAULT 0,
                GroupName TEXT NOT NULL DEFAULT '',
                Note TEXT NOT NULL DEFAULT '',
                Location TEXT NOT NULL DEFAULT '',
                Headline TEXT NOT NULL DEFAULT '',
                RemovedAt TEXT NOT NULL DEFAULT '',
                MessageCount INTEGER NOT NULL DEFAULT 0,
                LastMessageDate TEXT NOT NULL DEFAULT '',
                EndorsementCount INTEGER NOT NULL DEFAULT 0,
                InvitationDirection TEXT NOT NULL DEFAULT ''
            );
            """.trimIndent()
        )
        db.execSQL("CREATE INDEX IF NOT EXISTS IX_Connections_Status ON Connections(Status);")
        createInvitationsTable(db)
    }

    override fun onUpgrade(db: SQLiteDatabase, oldVersion: Int, newVersion: Int) = createInvitationsTable(db)

    private fun createInvitationsTable(db: SQLiteDatabase) {
        db.execSQL(
            """
            CREATE TABLE IF NOT EXISTS Invitations (
                Key TEXT PRIMARY KEY,
                Direction TEXT NOT NULL DEFAULT '',
                PersonName TEXT NOT NULL DEFAULT '',
                ProfileUrl TEXT NOT NULL DEFAULT '',
                SentAtRaw TEXT NOT NULL DEFAULT '',
                SentTicks INTEGER NOT NULL DEFAULT 0,
                Message TEXT NOT NULL DEFAULT '',
                Status INTEGER NOT NULL DEFAULT 0
            );
            """.trimIndent()
        )
        db.execSQL("CREATE INDEX IF NOT EXISTS IX_Invitations_Direction ON Invitations(Direction);")
    }

    suspend fun loadInvitations(): List<InvitationItem> = withContext(Dispatchers.IO) {
        val list = ArrayList<InvitationItem>()
        readableDatabase.rawQuery(
            "SELECT Key, Direction, PersonName, ProfileUrl, SentAtRaw, SentTicks, Message, Status FROM Invitations ORDER BY SentTicks DESC",
            null
        ).use { c ->
            while (c.moveToNext()) {
                list.add(
                    InvitationItem(
                        key = c.getString(0),
                        direction = c.getString(1),
                        personName = c.getString(2),
                        profileUrl = c.getString(3),
                        sentAtRaw = c.getString(4),
                        sentTicks = c.getLong(5),
                        message = c.getString(6),
                        status = InvitationStatus.fromCode(c.getInt(7))
                    )
                )
            }
        }
        list
    }

    private fun transaction(block: SQLiteDatabase.() -> Unit) {
        val db = writableDatabase
        db.beginTransaction()
        try {
            db.block()
            db.setTransactionSuccessful()
        } finally {
            db.endTransaction()
        }
    }

    private fun SQLiteDatabase.insertInvitation(inv: InvitationItem): Boolean = insertWithOnConflict(
        "Invitations", null,
        ContentValues().apply {
            put("Key", inv.key)
            put("Direction", inv.direction)
            put("PersonName", inv.personName)
            put("ProfileUrl", inv.profileUrl)
            put("SentAtRaw", inv.sentAtRaw)
            put("SentTicks", inv.sentTicks)
            put("Message", inv.message)
            put("Status", InvitationStatus.PENDING.code)
        },
        SQLiteDatabase.CONFLICT_IGNORE
    ) != -1L

    /** Inserts new invitations; existing rows get refreshed details but keep their Status. Returns (added, updated). */
    suspend fun importInvitations(items: List<InvitationItem>): Pair<Int, Int> = withContext(Dispatchers.IO) {
        var added = 0
        var updated = 0
        transaction {
            for (inv in items) {
                if (insertInvitation(inv)) { added++; continue }
                execSQL(
                    "UPDATE Invitations SET PersonName = ?, ProfileUrl = ?, SentAtRaw = ?, SentTicks = ?, Message = ? WHERE Key = ?",
                    arrayOf(inv.personName, inv.profileUrl, inv.sentAtRaw, inv.sentTicks, inv.message, inv.key)
                )
                updated++
            }
        }
        added to updated
    }

    /** Upserts live-scraped pending sent invitations; outgoing pending rows no longer on LinkedIn become Closed. Returns (added, closed). */
    suspend fun syncLiveSentInvitations(live: List<InvitationItem>): Pair<Int, Int> = withContext(Dispatchers.IO) {
        var added = 0
        val pendingKeys = HashSet<String>()
        transaction {
            rawQuery("SELECT Key FROM Invitations WHERE Direction = 'OUTGOING' AND Status = 0", null).use { c ->
                while (c.moveToNext()) pendingKeys.add(c.getString(0))
            }
            for (inv in live) {
                pendingKeys.remove(inv.key)
                if (insertInvitation(inv)) { added++; continue }
                execSQL(
                    """
                    UPDATE Invitations SET
                        PersonName = CASE WHEN ? != '' THEN ? ELSE PersonName END,
                        ProfileUrl = ?,
                        SentAtRaw = CASE WHEN SentTicks = 0 THEN ? ELSE SentAtRaw END,
                        SentTicks = CASE WHEN SentTicks = 0 THEN ? ELSE SentTicks END,
                        Status = 0
                    WHERE Key = ?
                    """.trimIndent(),
                    arrayOf(inv.personName, inv.personName, inv.profileUrl, inv.sentAtRaw, inv.sentTicks, inv.key)
                )
            }
            for (k in pendingKeys) execSQL("UPDATE Invitations SET Status = 2 WHERE Key = ?", arrayOf(k))
        }
        added to pendingKeys.size
    }

    suspend fun updateInvitationStatus(keys: Collection<String>, status: InvitationStatus) = withContext(Dispatchers.IO) {
        transaction {
            for (k in keys) execSQL("UPDATE Invitations SET Status = ? WHERE Key = ?", arrayOf<Any>(status.code, k))
        }
    }

    suspend fun loadAll(): List<ConnectionItem> = withContext(Dispatchers.IO) {
        val db = readableDatabase
        val list = ArrayList<ConnectionItem>(32000)
        val sql = """
            SELECT Key, RowIndex, FirstName, LastName, Url, Company, Position,
                   ConnectedOnRaw, ConnectedYear, ConnectedEpochDay, Status,
                   GroupName, Note, Location, Headline, RemovedAt,
                   MessageCount, LastMessageDate, EndorsementCount, InvitationDirection
            FROM Connections
            WHERE TRIM(Url) != '' OR TRIM(FirstName) != '' OR TRIM(LastName) != ''
            ORDER BY RowIndex ASC
        """.trimIndent()

        db.rawQuery(sql, null).use { c ->
            while (c.moveToNext()) {
                list.add(
                    ConnectionItem(
                        key = c.getString(0),
                        rowIndex = c.getInt(1),
                        firstName = c.getString(2),
                        lastName = c.getString(3),
                        url = c.getString(4),
                        company = c.getString(5),
                        position = c.getString(6),
                        connectedOnRaw = c.getString(7),
                        connectedYear = c.getString(8),
                        connectedEpochDay = c.getLong(9),
                        status = ConnectionStatus.fromCode(c.getInt(10)),
                        groupName = c.getString(11),
                        note = c.getString(12),
                        location = c.getString(13),
                        headline = c.getString(14),
                        removedAt = c.getString(15),
                        messageCount = c.getInt(16),
                        lastMessageDate = c.getString(17),
                        endorsementCount = c.getInt(18),
                        invitationDirection = c.getString(19)
                    )
                )
            }
        }
        list
    }

    suspend fun importConnections(items: List<ConnectionItem>): Pair<Int, Int> = withContext(Dispatchers.IO) {
        val db = writableDatabase
        var added = 0
        var existing = 0
        db.beginTransaction()
        try {
            val stmt = db.compileStatement(
                """
                INSERT OR IGNORE INTO Connections
                (Key, RowIndex, FirstName, LastName, Url, Company, Position,
                 ConnectedOnRaw, ConnectedYear, ConnectedEpochDay, Status,
                 GroupName, Note, Location, Headline, RemovedAt,
                 MessageCount, LastMessageDate, EndorsementCount, InvitationDirection)
                VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?)
                """.trimIndent()
            )
            for (item in items) {
                stmt.clearBindings()
                stmt.bindString(1, item.key)
                stmt.bindLong(2, item.rowIndex.toLong())
                stmt.bindString(3, item.firstName)
                stmt.bindString(4, item.lastName)
                stmt.bindString(5, item.url)
                stmt.bindString(6, item.company)
                stmt.bindString(7, item.position)
                stmt.bindString(8, item.connectedOnRaw)
                stmt.bindString(9, item.connectedYear)
                stmt.bindLong(10, item.connectedEpochDay)
                stmt.bindLong(11, item.status.code.toLong())
                stmt.bindString(12, item.groupName)
                stmt.bindString(13, item.note)
                stmt.bindString(14, item.location)
                stmt.bindString(15, item.headline)
                stmt.bindString(16, item.removedAt)
                stmt.bindLong(17, item.messageCount.toLong())
                stmt.bindString(18, item.lastMessageDate)
                stmt.bindLong(19, item.endorsementCount.toLong())
                stmt.bindString(20, item.invitationDirection)
                if (stmt.executeInsert() != -1L) added++ else existing++
            }
            db.setTransactionSuccessful()
        } finally {
            db.endTransaction()
        }
        added to existing
    }

    suspend fun updateItems(items: List<ConnectionItem>) = withContext(Dispatchers.IO) {
        if (items.isEmpty()) return@withContext
        val db = writableDatabase
        db.beginTransaction()
        try {
            val cv = ContentValues()
            for (item in items) {
                cv.clear()
                cv.put("Status", item.status.code)
                cv.put("GroupName", item.groupName)
                cv.put("Note", item.note)
                cv.put("Location", item.location)
                cv.put("Headline", item.headline)
                cv.put("RemovedAt", item.removedAt)
                db.update("Connections", cv, "Key = ?", arrayOf(item.key))
            }
            db.setTransactionSuccessful()
        } finally {
            db.endTransaction()
        }
    }

    suspend fun deleteKeys(keys: List<String>) = withContext(Dispatchers.IO) {
        if (keys.isEmpty()) return@withContext
        val db = writableDatabase
        db.beginTransaction()
        try {
            for (key in keys) {
                db.delete("Connections", "Key = ?", arrayOf(key))
            }
            db.setTransactionSuccessful()
        } finally {
            db.endTransaction()
        }
    }

    suspend fun applyInteractions(statsBySlug: Map<String, InteractionStats>): Int = withContext(Dispatchers.IO) {
        if (statsBySlug.isEmpty()) return@withContext 0
        val db = writableDatabase
        val matches = ArrayList<Pair<String, InteractionStats>>()
        db.rawQuery("SELECT Key, Url FROM Connections WHERE TRIM(Url) != ''", null).use { c ->
            while (c.moveToNext()) {
                val slug = CsvParser.normalizeProfileSlug(c.getString(1))
                val st = statsBySlug[slug]
                if (st != null) matches.add(c.getString(0) to st)
            }
        }
        if (matches.isEmpty()) return@withContext 0

        db.beginTransaction()
        try {
            val cv = ContentValues()
            for ((key, st) in matches) {
                cv.clear()
                cv.put("MessageCount", st.messageCount)
                cv.put("LastMessageDate", st.lastMessageDate)
                cv.put("EndorsementCount", st.endorsementCount)
                cv.put("InvitationDirection", st.invitationDirection)
                db.update("Connections", cv, "Key = ?", arrayOf(key))
            }
            db.setTransactionSuccessful()
        } finally {
            db.endTransaction()
        }
        matches.size
    }
}
