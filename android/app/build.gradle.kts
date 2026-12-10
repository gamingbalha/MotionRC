plugins {
    id("com.android.application")
}

android {
    namespace = "io.github.rcsimbridge"
    compileSdk = 36

    defaultConfig {
        applicationId = "io.github.rcsimbridge"
        minSdk = 26
        targetSdk = 36
        versionCode = 1
        versionName = "0.1.0"
    }

    sourceSets {
        getByName("main") {
            // Phase 1 stand-in for the PC: bundle the example car profiles from /profiles.
            assets.directories.add("../../profiles")
        }
    }

    compileOptions {
        sourceCompatibility = JavaVersion.VERSION_17
        targetCompatibility = JavaVersion.VERSION_17
    }
}

dependencies {
    implementation("com.github.mik3y:usb-serial-for-android:3.12.0")
    testImplementation("junit:junit:4.13.2")
}
