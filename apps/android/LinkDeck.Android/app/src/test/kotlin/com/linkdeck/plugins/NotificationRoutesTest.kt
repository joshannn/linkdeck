package com.linkdeck.plugins

import org.junit.Assert.*
import org.junit.Test

class NotificationRoutesTest {
    private val a = Any()
    private val b = Any()
    private val removed = mutableListOf<Pair<Any, String>>()
    private val routes = NotificationRoutes<Any>(2)
    private fun dismiss(peer: Any, id: String) { removed.add(peer to id) }

    private fun post(peer: Any, key: String = "local-key", reply: Boolean = true): String {
        var id = ""
        routes.post(peer, key, reply, ::dismiss) { id = it; true }
        return id
    }

    @Test fun actionsAreScopedToTheReceivingSession() {
        val first = post(a)
        val second = post(b)
        assertNotEquals(first, second)
        assertFalse(first.contains("local-key"))
        assertNull(routes.resolve(a, "local-key", false))
        assertNull(routes.resolve(b, first, true))
        assertNull(routes.resolve(a, second, false))
        assertEquals("local-key", routes.resolve(a, first, true))
        routes.prune { it === b }
        assertNull(routes.resolve(a, first, false))
        assertEquals("local-key", routes.resolve(b, second, true))
    }

    @Test fun removalReachesBothRecipientsExactlyOnceAndKeyReuseGetsANewId() {
        val first = post(a)
        val second = post(b)
        routes.remove("local-key", ::dismiss)
        routes.remove("local-key", ::dismiss)
        assertEquals(listOf(a to first, b to second), removed)
        assertNotEquals(first, post(a))
        assertNull(routes.resolve(a, first, true))
    }

    @Test fun updateRevokesReplyAndFailedDeliveryRetiresOldRoute() {
        val id = post(a)
        assertEquals(id, post(a, reply = false))
        assertNull(routes.resolve(a, id, true))
        assertEquals("local-key", routes.resolve(a, id, false))
        routes.post(a, "local-key", true, ::dismiss) { false }
        assertNull(routes.resolve(a, id, false))
        assertEquals(a to id, removed.single())
    }

    @Test fun boundedCacheDismissesOnlyTheEvictedToast() {
        val id = post(a)
        val other = post(b)
        post(a, "new-key")
        assertEquals(a to id, removed.single())
        assertNull(routes.resolve(a, id, false))
        assertEquals("local-key", routes.resolve(b, other, true))
    }

    @Test fun windowsTagsAreScopedToThePairAndRequireAWindowsId() {
        val tag = windowsAlertTag("pc", "pin", "42")
        assertNotNull(tag)
        assertEquals(tag, windowsAlertTag("pc", "pin", "windows:42"))
        assertNotEquals(tag, windowsAlertTag("pc2", "pin", "42"))
        assertNotEquals(tag, windowsAlertTag("pc", "new-pin", "42"))
        assertNull(windowsAlertTag("pc", null, "42"))
        assertNull(windowsAlertTag("pc", "pin", "phone-42"))
        assertNull(windowsAlertTag("pc", "pin", "4294967296"))
    }
}
