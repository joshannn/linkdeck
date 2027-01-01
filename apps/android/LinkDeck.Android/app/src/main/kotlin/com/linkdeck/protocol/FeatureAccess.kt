package com.linkdeck.protocol

internal object FeatureAccess {
    // Freeze the feature set that legacy empty lists meant. New features require opt-in.
    val legacyDefaults = setOf(
        "media", "volume", "clipboard", "power", "input", "notification",
        "file", "status", "command", "phone", "findphone", "screenshot",
        "wol", "mic", "lock", "ping", "screen"
    )

    fun transport(type: String) = when (type) {
        PacketType.IDENTITY, PacketType.PAIR_REQUEST, PacketType.PAIR_ACCEPT, PacketType.PAIR_REJECT,
        PacketType.PAIR_UNPAIR, PacketType.HEARTBEAT_PING, PacketType.HEARTBEAT_PONG -> true
        else -> false
    }

    fun owns(source: Any, current: Any?, device: PairedDevice?, fingerprint: String?): Boolean =
        source === current && device != null && !device.connectionPaused && !fingerprint.isNullOrBlank() &&
            device.certFingerprint.equals(fingerprint, ignoreCase = true)

    fun feature(type: String): String? {
        if (!type.startsWith("linkdeck.")) return null
        val end = type.indexOf('.', 9)
        if (end <= 9 || end == type.lastIndex) return null
        return type.substring(9, end).takeIf { it in legacyDefaults }
    }

    fun allows(device: PairedDevice?, type: String, sending: Boolean): Boolean {
        if (device == null || device.connectionPaused) return false
        val plugin = feature(type) ?: return false
        val allowed = if (sending) device.sendPlugins else device.enabledPlugins
        return plugin in allowed &&
            (type != PacketType.SCREEN_SHARE_INPUT || "input" in allowed)
    }
}
