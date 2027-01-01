package com.linkdeck.protocol

import kotlinx.serialization.json.JsonArray
import kotlinx.serialization.json.JsonElement
import kotlinx.serialization.json.JsonPrimitive

internal data class FeatureEvent(
    val feature: String, val sending: Boolean, val allowed: Boolean, val timestamp: Long, val count: Int
)

/** One connection only. Never retain packet bodies, arbitrary action strings or peer identifiers. */
internal class SessionActivity {
    private val events = ArrayDeque<FeatureEvent>()

    @Synchronized fun record(type: String, sending: Boolean, allowed: Boolean) {
        val feature = FeatureAccess.feature(type) ?: return
        val last = events.firstOrNull()
        val count = if (last != null && last.feature == feature && last.sending == sending && last.allowed == allowed) {
            events.removeFirst().count + 1
        } else 1
        events.addFirst(FeatureEvent(feature, sending, allowed, System.currentTimeMillis(), count))
        if (events.size > 24) events.removeLast()
    }

    @Synchronized fun snapshot() = events.toList()
    @Synchronized fun clear() = events.clear()

    companion object {
        fun capabilities(value: JsonElement?): Set<String>? = (value as? JsonArray)?.mapNotNull {
            (it as? JsonPrimitive)?.content?.takeIf { name -> name in FeatureAccess.legacyDefaults }
        }?.toSet()
    }
}
