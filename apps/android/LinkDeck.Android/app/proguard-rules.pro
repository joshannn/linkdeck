# Add project specific ProGuard rules here.
-keep class com.linkdeck.protocol.** { *; }
-keepclassmembers class com.linkdeck.protocol.Packet { *; }
-keepclassmembers class com.linkdeck.protocol.PacketBody { *; }

# kotlinx.serialization
-keepattributes *Annotation*, InnerClasses
-dontnote kotlinx.serialization.AnnotationsKt
-keepclassmembers class kotlinx.serialization.json.** { *** Companion; }
-keepclasseswithmembers class kotlinx.serialization.json.** { kotlinx.serialization.KSerializer serializer(...); }
-keep,includedescriptorclasses class com.linkdeck.**$$serializer { *; }
-keepclassmembers class com.linkdeck.** { *** Companion; }
-keepclasseswithmembers class com.linkdeck.** { kotlinx.serialization.KSerializer serializer(...); }
