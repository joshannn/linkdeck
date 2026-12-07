package com.linkdeck.ui.navigation

object Routes {
    const val DEVICE_LIST = "device_list"
    const val PAIRING = "pairing/{deviceId}/{deviceName}/{code}"
    const val MEDIA = "media/{deviceId}"
    const val TOUCHPAD = "touchpad/{deviceId}"
    const val KEYBOARD = "keyboard/{deviceId}"
    const val PRESENTATION = "presentation/{deviceId}"
    const val POWER = "power/{deviceId}"
    const val CLIPBOARD = "clipboard/{deviceId}"
    const val FILES = "files/{deviceId}"
    const val FILE_BROWSER = "file_browser/{deviceId}"
    const val COMMANDS = "commands/{deviceId}"
    const val STATUS = "status/{deviceId}"
    const val SCREENSHOT = "screenshot/{deviceId}"
    const val SCREEN_SHARE = "screen_share/{deviceId}"
    const val SETTINGS = "settings"
    const val LOGS = "logs"
    const val PLUGIN_SETTINGS = "plugin_settings/{deviceId}"

    fun pairing(deviceId: String, deviceName: String, code: String) =
        "pairing/$deviceId/$deviceName/$code"

    fun media(deviceId: String) = "media/$deviceId"
    fun touchpad(deviceId: String) = "touchpad/$deviceId"
    fun keyboard(deviceId: String) = "keyboard/$deviceId"
    fun presentation(deviceId: String) = "presentation/$deviceId"
    fun power(deviceId: String) = "power/$deviceId"
    fun clipboard(deviceId: String) = "clipboard/$deviceId"
    fun files(deviceId: String) = "files/$deviceId"
    fun fileBrowser(deviceId: String) = "file_browser/$deviceId"
    fun commands(deviceId: String) = "commands/$deviceId"
    fun status(deviceId: String) = "status/$deviceId"
    fun screenshot(deviceId: String) = "screenshot/$deviceId"
    fun screenShare(deviceId: String) = "screen_share/$deviceId"
    fun pluginSettings(deviceId: String) = "plugin_settings/$deviceId"
}
