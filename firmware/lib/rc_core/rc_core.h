// rc_core: the hardware-independent part of the firmware.
// Protocol parsing, pulse mapping and the arming / watchdog state machine.
// No Arduino includes, so it also builds and runs in native unit tests.
// Message formats: see protocol/PROTOCOL.md (the source of truth).
#pragma once

#include <stddef.h>
#include <stdint.h>

namespace rc {

constexpr int kProtocolVersion = 1;
constexpr size_t kMaxLine = 128;  // including the terminating 0

enum class State : uint8_t { Idle = 0, Arming = 1, Locked = 2, Active = 3, Failsafe = 4 };

struct Channel {
  uint16_t min_us;
  uint16_t center_us;
  uint16_t max_us;
  bool reverse;
};

struct Config {
  uint16_t id;
  uint16_t hz;
  uint16_t arm_ms;
  uint16_t wd_ms;
  Channel steer;
  Channel esc;
  uint8_t esc_mode;  // 0 = forward/brake, others reserved
  uint8_t max_thr_pct;
};

struct Command {
  int16_t steer;      // -1000..1000
  uint16_t throttle;  // 0..1000
  uint16_t brake;     // 0..1000
  bool full_range;    // flags bit 0: skip max_thr_pct (bench calibration only)
};

enum class Msg : uint8_t { Invalid, Version, Config, Command, Ping };

// Also sent to the phone as E,<code> when a K line is rejected.
enum Err : uint8_t { kOk = 0, kErrChecksum = 1, kErrFormat = 2, kErrRange = 3, kErrUnsupported = 4 };

struct Parsed {
  Msg type;
  Err err;      // reason when type == Msg::Invalid
  char letter;  // first character of the line
  Config config;
  Command command;
  uint16_t ping_id;
};

// Parses one line without the trailing '\n' (a trailing '\r' is ignored).
Parsed parseLine(const char* line);

// XOR of n bytes.
uint8_t checksum(const char* s, size_t n);

// Appends "*CS\n" to the len bytes in buf. Returns the new length, 0 if it does not fit.
size_t finishLine(char* buf, size_t cap, size_t len);

// Maps f in -1000..1000 to a pulse width in µs using the channel calibration.
uint16_t mapChannel(const Channel& ch, int32_t f);

// LEDC duty value for a pulse width at a given frequency and resolution.
uint32_t pulseToDuty(uint16_t us, uint16_t hz, uint8_t bits);

class Core {
 public:
  // Returns false if the config is identical to the active one (ignored).
  bool applyConfig(const Config& c, uint32_t now_ms);
  void onCommand(const Command& c, uint32_t now_ms);
  // Call often (every loop). Runs the watchdog and computes the outputs.
  void update(uint32_t now_ms);

  State state() const { return state_; }
  uint16_t configId() const { return state_ == State::Idle ? 0 : cfg_.id; }
  uint16_t hz() const { return cfg_.hz; }
  uint16_t steerUs() const { return steer_us_; }  // 0 = no output
  uint16_t escUs() const { return esc_us_; }      // 0 = no output
  uint16_t commandAgeMs(uint32_t now_ms) const;

 private:
  State state_ = State::Idle;
  Config cfg_{};
  Command cmd_{};
  bool fresh_cmd_ = false;  // cleared once stale, so a millis() wrap cannot revive an old command
  bool ever_cmd_ = false;
  uint32_t last_cmd_ms_ = 0;
  uint32_t arm_start_ms_ = 0;
  uint16_t steer_us_ = 0;
  uint16_t esc_us_ = 0;
};

}  // namespace rc
