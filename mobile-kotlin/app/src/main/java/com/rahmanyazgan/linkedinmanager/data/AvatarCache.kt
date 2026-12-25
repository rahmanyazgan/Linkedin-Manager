package com.rahmanyazgan.linkedinmanager.data

import android.content.Context
import android.graphics.Bitmap
import android.graphics.BitmapFactory
import android.util.LruCache
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import java.io.File
import java.net.HttpURLConnection
import java.net.URL
import java.security.MessageDigest
import java.util.concurrent.ConcurrentHashMap

class AvatarCache(context: Context) {
    private val cacheDir = File(context.cacheDir, "linkedin_photo_cache").apply { mkdirs() }
    private val fileIndex = ConcurrentHashMap<String, Boolean>()
    private val memCache = object : LruCache<String, Bitmap>(240) {}

    suspend fun warmupIndex() = withContext(Dispatchers.IO) {
        fileIndex.clear()
        cacheDir.listFiles()?.forEach { f ->
            if (f.isFile && f.name.endsWith(".jpg")) {
                fileIndex[f.name] = true
            }
        }
    }

    fun getMemoryBitmap(key: String): Bitmap? = memCache.get(key)

    fun hasCachedPhoto(key: String): Boolean {
        if (fileIndex.isEmpty()) return false
        return fileIndex.containsKey(fileNameFor(key))
    }

    suspend fun loadFromDisk(key: String): Bitmap? = withContext(Dispatchers.IO) {
        memCache.get(key)?.let { return@withContext it }
        val fname = fileNameFor(key)
        if (!fileIndex.containsKey(fname)) return@withContext null
        val file = File(cacheDir, fname)
        if (!file.exists()) {
            fileIndex.remove(fname)
            return@withContext null
        }
        runCatching {
            val opts = BitmapFactory.Options().apply { inSampleSize = 2 }
            BitmapFactory.decodeFile(file.absolutePath, opts)?.also { memCache.put(key, it) }
        }.getOrNull()
    }

    suspend fun downloadAndCache(key: String, imageUrl: String): Bitmap? = withContext(Dispatchers.IO) {
        if (imageUrl.isBlank()) return@withContext null
        runCatching {
            val conn = (URL(imageUrl).openConnection() as HttpURLConnection).apply {
                connectTimeout = 8000
                readTimeout = 8000
                setRequestProperty("User-Agent", "Mozilla/5.0")
            }
            val bytes = conn.inputStream.use { it.readBytes() }
            conn.disconnect()
            if (bytes.size < 200) return@runCatching null

            val fname = fileNameFor(key)
            File(cacheDir, fname).writeBytes(bytes)
            fileIndex[fname] = true

            val opts = BitmapFactory.Options().apply { inSampleSize = 2 }
            BitmapFactory.decodeByteArray(bytes, 0, bytes.size, opts)?.also { memCache.put(key, it) }
        }.getOrNull()
    }

    fun deletePhoto(key: String) {
        memCache.remove(key)
        val fname = fileNameFor(key)
        fileIndex.remove(fname)
        runCatching { File(cacheDir, fname).delete() }
    }

    fun deletePhotos(keys: Collection<String>) {
        keys.forEach { deletePhoto(it) }
    }

    private fun fileNameFor(key: String): String {
        val digest = MessageDigest.getInstance("SHA-256").digest(key.toByteArray(Charsets.UTF_8))
        val hex = buildString(16) {
            for (i in 0 until 8) {
                append("%02x".format(digest[i]))
            }
        }
        return "$hex.jpg"
    }
}
