// RC Sim Bridge firmware: USB serial commands in, RC servo / ESC pulses out.
// All logic lives in lib/rc_core. This file only does the hardware I/O.
#include <Arduino.h>
#include <driver/ledc.h>
#include <esp_system.h>
#include <sdkconfig.h>

#include "rc_core.h"

#ifndef PIN_STEER
#error "PIN_STEER is not set. Define it in platformio.ini build_flags."
#endif
#ifndef PIN_ESC
#error "PIN_ESC is not set. Define it in platformio.ini build_flags."
#endif
#ifndef USB_BAUD
#define USB_BAUD 115200
#endif

static const char* const kFwVersion = "0.2.0";
// 14 bit is the highest LEDC resolution the ESP32-S3 has (the classic ESP32 goes to 20).
static const ledc_timer_bit_t kPwmBits = LEDC_TIMER_14_BIT;
static const ledc_channel_t kSteerChannel = LEDC_CHANNEL_0;
static const ledc_channel_t kEscChannel = LEDC_CHANNEL_1;
static const uint32_t kStatusPeriodMs = 100;
static const int kMaxBytesPerLoop = 256;  // keeps loop() short even if the host floods us

static rc::Core core;
static char rxBuf[rc::kMaxLine];
static size_t rxLen = 0;
static bool rxOverflow = false;
static uint32_t rxOk = 0;
static uint32_t rxErr = 0;
static uint16_t pwmHz = 0;  // 0 = LEDC not started, pins are plain low outputs
static uint16_t outSteerUs = 0;
static uint16_t outEscUs = 0;
static uint32_t lastStatusMs = 0;

static void sendLine(char* buf, int len) {
  if (len <= 0) return;
  const size_t n = rc::finishLine(buf, rc::kMaxLine, static_cast<size_t>(len));
  // Never block: a host that stops reading must not stall the watchdog in loop().
  if (n > 0 && Serial.availableForWrite() >= static_cast<int>(n)) {
    Serial.write(reinterpret_cast<const uint8_t*>(buf), n);
  }
}

static void sendHello() {
  char out[rc::kMaxLine];
  sendLine(out, snprintf(out, sizeof out, "H,%d,%s,%s,%d,%lu", rc::kProtocolVersion, kFwVersion, CONFIG_IDF_TARGET,
                         static_cast<int>(esp_reset_reason()), static_cast<unsigned long>(millis())));
}

static void sendStatus(uint32_t now) {
  char out[rc::kMaxLine];
  sendLine(out, snprintf(out, sizeof out, "S,%u,%u,%u,%u,%lu,%lu,%u", static_cast<unsigned>(core.state()),
                         core.configId(), core.steerUs(), core.escUs(), static_cast<unsigned long>(rxOk),
                         static_cast<unsigned long>(rxErr), core.commandAgeMs(now)));
}

static void pwmStart(uint16_t hz) {
  ledc_timer_config_t timer = {};
  timer.speed_mode = LEDC_LOW_SPEED_MODE;  // the only mode the S3 has
  timer.duty_resolution = kPwmBits;
  timer.timer_num = LEDC_TIMER_0;
  timer.freq_hz = hz;
  timer.clk_cfg = LEDC_AUTO_CLK;
  ESP_ERROR_CHECK(ledc_timer_config(&timer));

  const int pins[] = {PIN_STEER, PIN_ESC};
  const ledc_channel_t channels[] = {kSteerChannel, kEscChannel};
  for (int i = 0; i < 2; i++) {
    ledc_channel_config_t ch = {};
    ch.gpio_num = pins[i];
    ch.speed_mode = LEDC_LOW_SPEED_MODE;
    ch.channel = channels[i];
    ch.timer_sel = LEDC_TIMER_0;
    ch.duty = 0;
    ch.hpoint = 0;
    ESP_ERROR_CHECK(ledc_channel_config(&ch));
  }
  pwmHz = hz;
}

static void pwmWrite(ledc_channel_t channel, uint16_t us) {
  ledc_set_duty(LEDC_LOW_SPEED_MODE, channel, rc::pulseToDuty(us, pwmHz, kPwmBits));
  ledc_update_duty(LEDC_LOW_SPEED_MODE, channel);  // takes effect at the next period, no glitch
}

static void applyOutputs() {
  if (core.state() == rc::State::Idle) return;  // no config yet: pins stay low, no pulses
  if (pwmHz == 0) {
    pwmStart(core.hz());
  } else if (pwmHz != core.hz()) {
    ESP_ERROR_CHECK(ledc_set_freq(LEDC_LOW_SPEED_MODE, LEDC_TIMER_0, core.hz()));
    pwmHz = core.hz();
    outSteerUs = outEscUs = 0;  // duty depends on the frequency: force a rewrite
  }
  if (core.steerUs() != outSteerUs) {
    outSteerUs = core.steerUs();
    pwmWrite(kSteerChannel, outSteerUs);
  }
  if (core.escUs() != outEscUs) {
    outEscUs = core.escUs();
    pwmWrite(kEscChannel, outEscUs);
  }
}

static void handleLine(const char* line) {
  const rc::Parsed p = rc::parseLine(line);
  const uint32_t now = millis();
  char out[rc::kMaxLine];
  switch (p.type) {
    case rc::Msg::Command:
      core.onCommand(p.command, now);
      break;
    case rc::Msg::Config:
      core.applyConfig(p.config, now);
      break;
    case rc::Msg::Ping:
      sendLine(out, snprintf(out, sizeof out, "P,%u", p.ping_id));
      break;
    case rc::Msg::Version:
      sendHello();
      break;
    case rc::Msg::Invalid:
      rxErr++;
      if (p.letter == 'K' && p.err != rc::kErrChecksum) {
        sendLine(out, snprintf(out, sizeof out, "E,%u", static_cast<unsigned>(p.err)));
      }
      return;
  }
  rxOk++;
}

static void readSerial() {
  for (int i = 0; i < kMaxBytesPerLoop && Serial.available() > 0; i++) {
    const char c = static_cast<char>(Serial.read());
    if (c == '\n') {
      if (rxOverflow) {
        rxErr++;
      } else if (rxLen > 0) {
        rxBuf[rxLen] = 0;
        handleLine(rxBuf);
      }
      rxLen = 0;
      rxOverflow = false;
    } else if (rxLen < sizeof rxBuf - 1) {
      rxBuf[rxLen++] = c;
    } else {
      rxOverflow = true;
    }
  }
}

void setup() {
  // First thing: hold both signal pins low. No pulses until a valid config arrives.
  pinMode(PIN_STEER, OUTPUT);
  digitalWrite(PIN_STEER, LOW);
  pinMode(PIN_ESC, OUTPUT);
  digitalWrite(PIN_ESC, LOW);

  Serial.begin(USB_BAUD);
  // Last resort against a firmware hang: the task watchdog reboots the chip (default 5 s).
  // After a reboot the pins carry no pulses, so the ESC's own signal-loss failsafe applies.
  enableLoopWDT();
  sendHello();
}

void loop() {
  readSerial();
  const uint32_t now = millis();
  core.update(now);
  applyOutputs();
  if (now - lastStatusMs >= kStatusPeriodMs) {
    lastStatusMs = now;
    sendStatus(now);
  }
}
