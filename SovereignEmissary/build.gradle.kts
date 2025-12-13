val ktorVersion = "3.3.0"
val serializationRuntimeVersion = "1.9.0"

plugins {
    id("java")
    id("org.jetbrains.kotlin.jvm") version "2.2.0"
    id("org.jetbrains.intellij.platform") version "2.9.0"
    id("org.jetbrains.kotlin.plugin.serialization") version "2.2.0"
}

group = "com.sovereign.emissary"
version = "0.1-ALPHA"

repositories {
    mavenCentral()
    gradlePluginPortal()
    intellijPlatform {
        defaultRepositories()
    }
}

intellijPlatform {
    pluginConfiguration {
        ideaVersion {
            sinceBuild = "251"
        }

        changeNotes = """
            Initial version
        """.trimIndent()
    }
}

// Configure IntelliJ Platform Gradle Plugin
// Read more: https://plugins.jetbrains.com/docs/intellij/tools-intellij-platform-gradle-plugin.html
dependencies {
    intellijPlatform {
        rider("2025.2.1") { useInstaller = false }
        jetbrainsRuntime()

        // bundledModule("intellij.rider")
        // bundledPlugins("com.jetbrains.xaml.previewer")

        implementation("io.ktor:ktor-client-core:${ktorVersion}")
        implementation("io.ktor:ktor-client-cio:${ktorVersion}")
        // The Content Negotiation plugin itself
        implementation("io.ktor:ktor-client-content-negotiation:${ktorVersion}")
        // The specific adapter for Kotlinx Serialization JSON
        implementation("io.ktor:ktor-serialization-kotlinx-json:${ktorVersion}")

        implementation("org.jetbrains.kotlinx:kotlinx-serialization-json:${serializationRuntimeVersion}")

        testFramework(org.jetbrains.intellij.platform.gradle.TestFrameworkType.Platform)
    }
}

tasks {
    // Set the JVM compatibility versions
    withType<JavaCompile> {
        sourceCompatibility = "21"
        targetCompatibility = "21"
    }
}

kotlin {
    compilerOptions {
        jvmTarget.set(org.jetbrains.kotlin.gradle.dsl.JvmTarget.JVM_21)
    }
}