package com.rahmanyazgan.linkedinmanager.data

import android.content.ContentValues
import android.content.Context
import android.database.sqlite.SQLiteDatabase
import android.database.sqlite.SQLiteOpenHelper
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext

class ConnectionsDbHelper(context: Context) :
    SQLiteOpenHelper(context, "connections.db", null, 1) {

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
    }

    override fun onUpgrade(db: SQLiteDatabase, oldVersion: Int, newVersion: Int) = Unit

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
