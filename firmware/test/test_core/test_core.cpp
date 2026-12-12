// Unit tests for lib/rc_core. Run on the PC: pio test -e native
// Proves the parser, the pulse mapping and the arming / watchdog / latch logic.
#include <string.h>
#include <unity.h>

#include "rc_core.h"

using namespace rc;

static const char* kConfigLine = "K,1,50,2000,250,1000,1500,2000,0,1000,1500,2000,0,0,30*79";

void setUp() {}
void tearDown() {}

static Config defaultConfig() {
  const Parsed p = parseLine(kConfigLine);
  TEST_ASSERT_EQUAL(Msg::Config, p.type);
  return p.config;
}

// Builds a valid line from a body by appending the checksum, then parses it.
static Parsed parseBody(const char* body) {
  char buf[kMaxLine];
  strcpy(buf, body);
  const size_t n = finishLine(buf, sizeof buf, strlen(body));
  buf[n - 1] = 0;  // drop '\n'
  return parseLine(buf);
}

static void test_protocol_vectors() {
  TEST_ASSERT_EQUAL(Msg::Command, parseLine("C,0,0,0,0*43").type);
  TEST_ASSERT_EQUAL(Msg::Command, parseLine("C,-250,400,0,0*6D").type);
  TEST_ASSERT_EQUAL(Msg::Command, parseLine("C,-250,400,0,0*6d").type);  // lower case hex
  TEST_ASSERT_EQUAL(Msg::Command, parseLine("C,0,0,0,0*43\r").type);
  TEST_ASSERT_EQUAL(Msg::Version, parseLine("V*56").type);
  const Parsed ping = parseLine("P,42*7A");
  TEST_ASSERT_EQUAL(Msg::Ping, ping.type);
  TEST_ASSERT_EQUAL_UINT16(42, ping.ping_id);

  const Config c = defaultConfig();
  TEST_ASSERT_EQUAL_UINT16(1, c.id);
  TEST_ASSERT_EQUAL_UINT16(50, c.hz);
  TEST_ASSERT_EQUAL_UINT16(1500, c.esc.center_us);
  TEST_ASSERT_EQUAL_UINT8(30, c.max_thr_pct);

  char buf[kMaxLine] = "C,0,0,0,0";
  TEST_ASSERT_EQUAL(13, finishLine(buf, sizeof buf, 9));
  TEST_ASSERT_EQUAL_STRING("C,0,0,0,0*43\n", buf);
}

static void test_rejects_bad_lines() {
  TEST_ASSERT_EQUAL(kErrChecksum, parseLine("C,0,0,0,0*44").err);
  TEST_ASSERT_EQUAL(kErrChecksum, parseLine("C,0,0,0,0").err);
  TEST_ASSERT_EQUAL(kErrChecksum, parseLine("C,0,0,0*").err);
  TEST_ASSERT_EQUAL(kErrChecksum, parseLine("ets Jun  8 2016 00:22:57").err);  // ESP32 boot ROM text
  TEST_ASSERT_EQUAL(kErrFormat, parseBody("C,0,0,0").err);              // field missing
  TEST_ASSERT_EQUAL(kErrFormat, parseBody("C,0,0,0,0,0").err);          // field too many
  TEST_ASSERT_EQUAL(kErrFormat, parseBody("C,0, 0,0,0").err);           // space
  TEST_ASSERT_EQUAL(kErrFormat, parseBody("C,0,1.5,0,0").err);          // not an integer
  TEST_ASSERT_EQUAL(kErrFormat, parseBody("X,1").err);                  // unknown type
  TEST_ASSERT_EQUAL(kErrRange, parseBody("C,1001,0,0,0").err);
  TEST_ASSERT_EQUAL(kErrRange, parseBody("C,0,-1,0,0").err);
  TEST_ASSERT_EQUAL(kErrRange, parseBody("C,0,0,1001,0").err);
  TEST_ASSERT_EQUAL(kErrRange, parseBody("C,0,0,0,2").err);             // reserved flags
  TEST_ASSERT_EQUAL(kErrRange, parseBody("K,0,50,2000,250,1000,1500,2000,0,1000,1500,2000,0,0,30").err);  // id 0
  TEST_ASSERT_EQUAL(kErrRange, parseBody("K,1,50,2000,250,1500,1500,2000,0,1000,1500,2000,0,0,30").err);  // min = center
  TEST_ASSERT_EQUAL(kErrRange, parseBody("K,1,50,2000,250,1000,1500,2000,0,1000,1500,2000,0,0,101").err);
  TEST_ASSERT_EQUAL(kErrRange, parseBody("K,1,400,2000,250,1000,1500,2500,0,1000,1500,2000,0,0,30").err);  // 2500 µs > 400 Hz period
  TEST_ASSERT_EQUAL(kErrUnsupported, parseBody("K,1,50,2000,250,1000,1500,2000,0,1000,1500,2000,0,1,30").err);
}

static void test_mapping() {
  const Channel ch = {1000, 1500, 2000, false};
  TEST_ASSERT_EQUAL_UINT16(1000, mapChannel(ch, -1000));
  TEST_ASSERT_EQUAL_UINT16(1500, mapChannel(ch, 0));
  TEST_ASSERT_EQUAL_UINT16(1750, mapChannel(ch, 500));
  TEST_ASSERT_EQUAL_UINT16(2000, mapChannel(ch, 1000));
  TEST_ASSERT_EQUAL_UINT16(2000, mapChannel(ch, 5000));  // clamped

  const Channel rev = {1000, 1500, 2000, true};
  TEST_ASSERT_EQUAL_UINT16(1000, mapChannel(rev, 1000));

  const Channel asym = {1100, 1500, 1800, false};
  TEST_ASSERT_EQUAL_UINT16(1800, mapChannel(asym, 1000));
  TEST_ASSERT_EQUAL_UINT16(1100, mapChannel(asym, -1000));

  TEST_ASSERT_EQUAL_UINT32(1229, pulseToDuty(1500, 50, 14));    // 1500 / 20000 * 16384
  TEST_ASSERT_EQUAL_UINT32(16384, pulseToDuty(2500, 400, 14));  // no 32 bit overflow
}

static void test_no_output_before_config() {
  Core core;
  core.onCommand({500, 1000, 0}, 0);
  core.update(10);
  TEST_ASSERT_EQUAL(State::Idle, core.state());
  TEST_ASSERT_EQUAL_UINT16(0, core.steerUs());
  TEST_ASSERT_EQUAL_UINT16(0, core.escUs());
  TEST_ASSERT_EQUAL_UINT16(0, core.configId());
}

static void test_arming_latch_watchdog() {
  Core core;
  TEST_ASSERT_TRUE(core.applyConfig(defaultConfig(), 0));
  TEST_ASSERT_EQUAL(State::Arming, core.state());
  TEST_ASSERT_EQUAL_UINT16(1500, core.escUs());

  // Throttle is held during arming: ESC stays neutral, steering follows.
  uint32_t t = 0;
  for (; t < 2000; t += 10) core.onCommand({1000, 1000, 0}, t);
  TEST_ASSERT_EQUAL(State::Arming, core.state());
  TEST_ASSERT_EQUAL_UINT16(1500, core.escUs());
  TEST_ASSERT_EQUAL_UINT16(2000, core.steerUs());

  // Arming done, but throttle is still held: latched.
  core.onCommand({0, 1000, 0}, t);
  TEST_ASSERT_EQUAL(State::Locked, core.state());
  TEST_ASSERT_EQUAL_UINT16(1500, core.escUs());

  // Throttle back to 0 releases the latch.
  core.onCommand({0, 0, 0}, t += 10);
  TEST_ASSERT_EQUAL(State::Active, core.state());

  // Full throttle is limited to 30 %: 1500 + 0.3 * 500.
  core.onCommand({0, 1000, 0}, t += 10);
  TEST_ASSERT_EQUAL_UINT16(1650, core.escUs());

  // Brake wins over throttle.
  core.onCommand({0, 1000, 500}, t += 10);
  TEST_ASSERT_EQUAL_UINT16(1250, core.escUs());

  // Link dies with throttle held: still active at 249 ms, failsafe at 250 ms.
  core.onCommand({800, 1000, 0}, t += 10);
  const uint32_t last = t;
  core.update(last + 249);
  TEST_ASSERT_EQUAL(State::Active, core.state());
  core.update(last + 250);
  TEST_ASSERT_EQUAL(State::Failsafe, core.state());
  TEST_ASSERT_EQUAL_UINT16(1500, core.escUs());
  TEST_ASSERT_EQUAL_UINT16(1500, core.steerUs());
  TEST_ASSERT_EQUAL_UINT16(250, core.commandAgeMs(last + 250));

  // Link comes back with the pedal held: no jump, latched until throttle 0.
  t = last + 1000;
  core.onCommand({800, 900, 0}, t);
  TEST_ASSERT_EQUAL(State::Locked, core.state());
  TEST_ASSERT_EQUAL_UINT16(1500, core.escUs());
  TEST_ASSERT_EQUAL_UINT16(1900, core.steerUs());
  core.onCommand({0, 0, 0}, t += 10);
  TEST_ASSERT_EQUAL(State::Active, core.state());

  // A new config (new id) while throttle is held latches throttle again, the same id is ignored.
  core.onCommand({0, 500, 0}, t += 10);
  Config c2 = defaultConfig();
  c2.id = 2;
  c2.max_thr_pct = 100;
  TEST_ASSERT_TRUE(core.applyConfig(c2, t += 10));
  TEST_ASSERT_EQUAL(State::Locked, core.state());
  TEST_ASSERT_EQUAL_UINT16(1500, core.escUs());
  TEST_ASSERT_EQUAL(State::Locked, core.state());
  TEST_ASSERT_FALSE(core.applyConfig(c2, t += 10));
  TEST_ASSERT_EQUAL_UINT16(2, core.configId());

  // Same id but different values (16 bit id collision): still applied.
  c2.max_thr_pct = 50;
  TEST_ASSERT_TRUE(core.applyConfig(c2, t += 10));
}

static void test_full_range_flag() {
  TEST_ASSERT_FALSE(parseBody("C,0,1000,0,0").command.full_range);
  const Command full = parseBody("C,0,1000,0,1").command;
  TEST_ASSERT_TRUE(full.full_range);

  Core core;
  core.applyConfig(defaultConfig(), 0);
  core.onCommand(full, 2000);  // the flag does not bypass the throttle latch
  core.onCommand(full, 2010);
  TEST_ASSERT_EQUAL(State::Locked, core.state());
  TEST_ASSERT_EQUAL_UINT16(1500, core.escUs());
  core.onCommand({0, 0, 0, false}, 2020);
  core.onCommand(full, 2030);
  TEST_ASSERT_EQUAL_UINT16(2000, core.escUs());
  core.onCommand({0, 1000, 0, false}, 2040);  // the limit is back with the next normal command
  TEST_ASSERT_EQUAL_UINT16(1650, core.escUs());
  core.onCommand({0, 1000, 500, true}, 2050);  // brake still wins
  TEST_ASSERT_EQUAL_UINT16(1250, core.escUs());
  core.onCommand(full, 2060);
  core.update(2060 + 250);  // nor the watchdog
  TEST_ASSERT_EQUAL(State::Failsafe, core.state());
  TEST_ASSERT_EQUAL_UINT16(1500, core.escUs());
}

static void test_stale_command_never_revives() {
  Core core;
  core.applyConfig(defaultConfig(), 0);
  core.onCommand({0, 0, 0}, 2000);
  core.update(2500);
  TEST_ASSERT_EQUAL(State::Failsafe, core.state());
  // millis() wraps after 49.7 days. The old command must not look fresh again.
  core.update(2000 + 100);
  TEST_ASSERT_EQUAL(State::Failsafe, core.state());
}

int main() {
  UNITY_BEGIN();
  RUN_TEST(test_protocol_vectors);
  RUN_TEST(test_rejects_bad_lines);
  RUN_TEST(test_mapping);
  RUN_TEST(test_no_output_before_config);
  RUN_TEST(test_arming_latch_watchdog);
  RUN_TEST(test_full_range_flag);
  RUN_TEST(test_stale_command_never_revives);
  return UNITY_END();
}
