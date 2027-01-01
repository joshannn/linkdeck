package com.linkdeck.protocol

// Match Windows. Only compare identity times from the same dialer.
internal data class ConnectionPriority(
    val phoneInitiated: Boolean, val clientTime: Long, val clientPort: Int
) {
    fun winsOver(other: ConnectionPriority) = compareValuesBy(this, other,
        { it.phoneInitiated }, { it.clientTime }, { it.clientPort }) > 0
}
