// SPDX-License-Identifier: GPL-2.0
/*
 * hp_ec_ffa - explorer for the embedded controller (EC) of the HP OmniBook X 14 (NVIDIA RTX Spark N1X). Read-only by
 * default; it can write only when loaded with allow_write=1 (see Safety below). Writing to the EC can leave a laptop
 * unbootable and may void its warranty.
 *
 * The laptop's ACPI firmware (DSDT, \_SB.FFA0) reaches the EC through an FF-A secure-partition service:
 *   EC service      884a63a0-3285-4120-83aa-eec008a0a546   0x13 = read  [cmd][addr u32 LE][len]  (0x12 = write)
 *   status service  a3e7f7cf-66ca-43b9-9b6e-9947b8e2a511   0x01 = "EC ready?" (firmware sends it before every access)
 * EC RAM is addressed as 0x06000000 + offset. The request/response travel in the 14 payload registers of
 * FFA_MSG_SEND_DIRECT_REQ2 (x4..x17); read data comes back starting at the first payload byte.
 *
 * Safety: read-only unless loaded with allow_write=1. Reads are limited to the configured ranges and never touch the EC
 * mailbox (0x600-0x6ff) or the handshake byte block (0x440-0x44f).
 *
 * With allow_write=1 there are exactly two write paths:
 *   fanmode  replays the BIOS's own \_SB.WMID.STPS sequence (HP thermal profile 0x4C): mailbox command 0x0E writes EC
 *            register 0x95 with one of the six values the BIOS uses (HP code 0..5 -> 1,0,2,3,5,8).
 *   poke     writes one EC RAM byte, only inside write_ranges (empty by default), never the mailbox/handshake bytes.
 *            The first value seen at each poked offset is saved and restored on "restore" and on module unload.
 *
 * debugfs (root):  /sys/kernel/debug/hp_ec/dump     hex dump of the ranges
 *                  /sys/kernel/debug/hp_ec/rpm      fan RPM (EC 0x530, 16-bit big-endian, as \_SB.FAN0.F1LS reads it)
 *                  /sys/kernel/debug/hp_ec/csv      "rpm,<hex bytes of all ranges>" for loggers
 *                  /sys/kernel/debug/hp_ec/fanmode  (allow_write) write an HP code 0..5
 *                  /sys/kernel/debug/hp_ec/poke     (allow_write) write "0xOFF 0xVAL"
 *                  /sys/kernel/debug/hp_ec/restore  (allow_write) write anything: put poked bytes back
 */
#include <linux/module.h>
#include <linux/arm_ffa.h>
#include <linux/debugfs.h>
#include <linux/delay.h>
#include <linux/device.h>
#include <linux/mutex.h>
#include <linux/seq_file.h>
#include <linux/string.h>
#include <linux/uaccess.h>
#include <linux/uuid.h>

#define EC_BASE     0x06000000u
#define CMD_READY   0x01   /* on the status service */
#define CMD_READ    0x13   /* on the EC service */
#define CMD_WRITE   0x12   /* on the EC service; only used when allow_write=1 */
#define RPM_OFFSET  0x530
#define MAX_RANGES  8
#define MAX_SAVED   64
/* EC mailbox, as used by the BIOS: 0x600 command, 0x601 status (0xFA = done), 0x602 register index, 0x603 value. */
#define MB_CMD 0x600
#define MB_STS 0x601
#define MB_IDX 0x602
#define MB_VAL 0x603
#define MB_WRITE_REG 0x0E
#define REG_THERMAL  0x95

static char *ec_uuid = "884a63a0-3285-4120-83aa-eec008a0a546";
module_param(ec_uuid, charp, 0444);
MODULE_PARM_DESC(ec_uuid, "FF-A service UUID of the EC (matched in RFC-4122 or GUID byte order)");
static char *st_uuid = "a3e7f7cf-66ca-43b9-9b6e-9947b8e2a511";
module_param(st_uuid, charp, 0444);
MODULE_PARM_DESC(st_uuid, "FF-A status-service UUID (optional)");
static char *ranges = "0x000-0x0ff,0x300-0x3ff,0x500-0x5ff";
module_param(ranges, charp, 0444);
MODULE_PARM_DESC(ranges, "EC RAM offsets to read, e.g. 0x500-0x5ff,0x000-0x0ff");

static bool allow_write;
module_param(allow_write, bool, 0444);
MODULE_PARM_DESC(allow_write, "Enable the fanmode/poke/restore files (default off: read-only)");
static char *write_ranges = "";
module_param(write_ranges, charp, 0444);
MODULE_PARM_DESC(write_ranges, "EC RAM offsets poke may write, e.g. 0x5b0-0x5bf (default: none)");

struct range { u32 start, end; };
static struct range rng[MAX_RANGES], wrng[MAX_RANGES];
static int nrng, nwrng;
static struct { u32 off; u8 orig; } saved[MAX_SAVED];
static int nsaved;
static struct ffa_device *ec_dev, *st_dev;
static struct dentry *dir;
static DEFINE_MUTEX(ec_lock);

static bool denied(u32 off)
{
	return (off >= 0x600 && off <= 0x6ff) || (off >= 0x440 && off <= 0x44f) || off > 0xfff;
}

static bool allowed(u32 off, u8 len)
{
	int i;
	u32 last = off + len - 1;

	if (off == RPM_OFFSET && len == 2)
		return true;
	for (u32 o = off; o <= last; o++)
		if (denied(o))
			return false;
	for (i = 0; i < nrng; i++)
		if (off >= rng[i].start && last <= rng[i].end)
			return true;
	return false;
}

static int send2(struct ffa_device *fd, struct ffa_send_direct_data2 *d)
{
	if (!fd->ops || !fd->ops->msg_ops || !fd->ops->msg_ops->sync_send_receive2)
		return -EOPNOTSUPP;
#ifdef HP_EC_SSR2_UUID
	return fd->ops->msg_ops->sync_send_receive2(fd, &fd->uuid, d);
#else
	return fd->ops->msg_ops->sync_send_receive2(fd, d);
#endif
}

/* Mirrors \_SB.FFA0.ERST: ask whether the EC is ready, at most twice; the firmware ignores the answer too. */
static void ec_ready(void)
{
	struct ffa_send_direct_data2 d;
	int i;

	if (!st_dev)
		return;
	for (i = 0; i < 2; i++) {
		memset(&d, 0, sizeof(d));
		d.data[0] = CMD_READY;
		if (!send2(st_dev, &d) && (d.data[0] & 0xff) == 0)
			return;
		usleep_range(1000, 2000);
	}
}

static int ec_read_raw(u32 off, u8 len, u8 *out)
{
	struct ffa_send_direct_data2 d;
	u64 addr = EC_BASE + off;
	int r, i;

	ec_ready();
	memset(&d, 0, sizeof(d));
	d.data[0] = (u64)CMD_READ | (addr << 8) | ((u64)len << 40);
	r = send2(ec_dev, &d);
	if (r)
		return r;
	for (i = 0; i < len; i++)
		out[i] = (d.data[0] >> (8 * i)) & 0xff;
	return 0;
}

static int ec_read(u32 off, u8 len, u8 *out)
{
	if (len == 0 || len > 8 || !allowed(off, len))
		return -EPERM;
	return ec_read_raw(off, len, out);
}

/* One byte, as \_SB.FFA0.SBUF sends it: [0x12][addr u32][len] in the first payload register, data from payload byte 8. */
static int ec_write_raw(u32 off, u8 val)
{
	struct ffa_send_direct_data2 d;
	u64 addr = EC_BASE + off;

	if (!allow_write)
		return -EPERM;
	ec_ready();
	memset(&d, 0, sizeof(d));
	d.data[0] = (u64)CMD_WRITE | (addr << 8) | (1ULL << 40);
	d.data[1] = val;
	return send2(ec_dev, &d);
}

/* \_SB.WMID.STPS, step by step: HP thermal profile code -> EC register 0x95 through mailbox command 0x0E. */
static const u8 hp_code_to_ec[6] = { 0x01, 0x00, 0x02, 0x03, 0x05, 0x08 };

static int ec_set_fanmode(int code)
{
	u8 sts, cmd = 0xff;
	int r;

	if (code < 0 || code > 5)
		return -EINVAL;
	r = ec_read_raw(MB_STS, 1, &sts);
	if (r)
		return r;
	if (sts != 0xFA && sts != 0) {
		msleep(100);
		return -EBUSY;   /* the BIOS gives up in this case too */
	}
	if ((r = ec_write_raw(MB_IDX, REG_THERMAL)) || (r = ec_write_raw(MB_VAL, hp_code_to_ec[code])) ||
	    (r = ec_write_raw(MB_CMD, MB_WRITE_REG)))
		return r;
	msleep(10);
	if (!ec_read_raw(MB_CMD, 1, &cmd) && cmd == 0) {
		msleep(10);
		if (!ec_read_raw(MB_STS, 1, &sts) && sts == 0xFA) {
			ec_write_raw(MB_STS, 0);
			ec_write_raw(MB_IDX, 0);
			ec_write_raw(MB_VAL, 0);
		}
	}
	pr_info("hp_ec_ffa: fan mode -> HP code %d (EC 0x95 = 0x%02x), mailbox cmd after = 0x%02x\n", code,
		hp_code_to_ec[code], cmd);
	return 0;
}

static bool in_write_ranges(u32 off)
{
	int i;

	if (denied(off))
		return false;
	for (i = 0; i < nwrng; i++)
		if (off >= wrng[i].start && off <= wrng[i].end)
			return true;
	return false;
}

static int ec_poke(u32 off, u8 val)
{
	int i;
	u8 orig;

	if (!in_write_ranges(off))
		return -EPERM;
	for (i = 0; i < nsaved && saved[i].off != off; i++)
		;
	if (i == nsaved) {
		if (nsaved == MAX_SAVED || ec_read_raw(off, 1, &orig))
			return -ENOSPC;
		saved[nsaved].off = off;
		saved[nsaved].orig = orig;
		nsaved++;
	}
	pr_info("hp_ec_ffa: poke 0x%03x = 0x%02x\n", off, val);
	return ec_write_raw(off, val);
}

static void ec_restore(void)
{
	while (nsaved > 0) {
		nsaved--;
		ec_write_raw(saved[nsaved].off, saved[nsaved].orig);
		pr_info("hp_ec_ffa: restored 0x%03x = 0x%02x\n", saved[nsaved].off, saved[nsaved].orig);
	}
}

static int dump_show(struct seq_file *s, void *unused)
{
	int i;
	u32 o;
	u8 b;

	mutex_lock(&ec_lock);
	for (i = 0; i < nrng; i++) {
		for (o = rng[i].start; o <= rng[i].end; o++) {
			if ((o - rng[i].start) % 16 == 0)
				seq_printf(s, "%s%03x:", o == rng[i].start ? "" : "\n", o);
			if (denied(o) || ec_read(o, 1, &b))
				seq_puts(s, " ??");
			else
				seq_printf(s, " %02x", b);
		}
		seq_puts(s, "\n");
	}
	mutex_unlock(&ec_lock);
	return 0;
}
DEFINE_SHOW_ATTRIBUTE(dump);

static int read_rpm(void)
{
	u8 b[2];
	int r = ec_read(RPM_OFFSET, 2, b);

	return r ? r : (b[0] << 8) | b[1];
}

static int rpm_show(struct seq_file *s, void *unused)
{
	int r;

	mutex_lock(&ec_lock);
	r = read_rpm();
	mutex_unlock(&ec_lock);
	seq_printf(s, "%d\n", r);
	return 0;
}
DEFINE_SHOW_ATTRIBUTE(rpm);

static int csv_show(struct seq_file *s, void *unused)
{
	int i;
	u32 o;
	u8 b;

	mutex_lock(&ec_lock);
	seq_printf(s, "%d,", read_rpm());
	for (i = 0; i < nrng; i++)
		for (o = rng[i].start; o <= rng[i].end; o++) {
			if (denied(o) || ec_read(o, 1, &b))
				seq_puts(s, "--");
			else
				seq_printf(s, "%02x", b);
		}
	seq_puts(s, "\n");
	mutex_unlock(&ec_lock);
	return 0;
}
DEFINE_SHOW_ATTRIBUTE(csv);

static ssize_t fanmode_write(struct file *f, const char __user *ubuf, size_t n, loff_t *pos)
{
	char buf[16] = {};
	int code, r;

	if (n >= sizeof(buf) || copy_from_user(buf, ubuf, n))
		return -EINVAL;
	if (kstrtoint(strim(buf), 0, &code))
		return -EINVAL;
	mutex_lock(&ec_lock);
	r = ec_set_fanmode(code);
	mutex_unlock(&ec_lock);
	return r ? r : n;
}

static ssize_t poke_write(struct file *f, const char __user *ubuf, size_t n, loff_t *pos)
{
	char buf[32] = {};
	unsigned int off, val;
	int r;

	if (n >= sizeof(buf) || copy_from_user(buf, ubuf, n))
		return -EINVAL;
	if (sscanf(buf, "%x %x", &off, &val) != 2 || val > 0xff)
		return -EINVAL;
	mutex_lock(&ec_lock);
	r = ec_poke(off, val);
	mutex_unlock(&ec_lock);
	return r ? r : n;
}

static ssize_t restore_write(struct file *f, const char __user *ubuf, size_t n, loff_t *pos)
{
	mutex_lock(&ec_lock);
	ec_restore();
	mutex_unlock(&ec_lock);
	return n;
}

static const struct file_operations fanmode_fops = { .owner = THIS_MODULE, .write = fanmode_write };
static const struct file_operations poke_fops = { .owner = THIS_MODULE, .write = poke_write };
static const struct file_operations restore_fops = { .owner = THIS_MODULE, .write = restore_write };

static bool uuid_matches(const uuid_t *dev_uuid, const char *s)
{
	uuid_t u;
	guid_t g;

	if (!uuid_parse(s, &u) && uuid_equal(dev_uuid, &u))
		return true;
	return !guid_parse(s, &g) && !memcmp(dev_uuid->b, g.b, sizeof(g.b));
}

static int find_cb(struct device *d, void *data)
{
	struct ffa_device *fd = to_ffa_dev(d);

	pr_info("hp_ec_ffa: FF-A partition 0x%04x uuid %pUb\n", fd->vm_id, &fd->uuid);
	if (!ec_dev && uuid_matches(&fd->uuid, ec_uuid))
		ec_dev = fd, get_device(d);
	else if (!st_dev && st_uuid && *st_uuid && uuid_matches(&fd->uuid, st_uuid))
		st_dev = fd, get_device(d);
	return 0;
}

static int parse_ranges(const char *p, struct range *out, int *count)
{
	char *end;

	while (p && *p && *count < MAX_RANGES) {
		u32 a = simple_strtoul(p, &end, 0), b;

		if (*end != '-')
			return -EINVAL;
		b = simple_strtoul(end + 1, &end, 0);
		if (b < a || b > 0xfff)
			return -EINVAL;
		out[*count].start = a;
		out[*count].end = b;
		(*count)++;
		p = *end == ',' ? end + 1 : end;
	}
	return 0;
}

static int __init hp_ec_init(void)
{
	int r = parse_ranges(ranges, rng, &nrng);

	if (r || !nrng || parse_ranges(write_ranges, wrng, &nwrng)) {
		pr_err("hp_ec_ffa: bad ranges '%s' / write_ranges '%s'\n", ranges, write_ranges);
		return -EINVAL;
	}
	bus_for_each_dev(&ffa_bus_type, NULL, NULL, find_cb);
	if (!ec_dev) {
		pr_err("hp_ec_ffa: no FF-A partition with EC uuid %s (see the partition list above)\n", ec_uuid);
		if (st_dev)
			put_device(&st_dev->dev);
		return -ENODEV;
	}
	pr_info("hp_ec_ffa: EC service on partition 0x%04x%s; %s, %d read range(s), %d write range(s)\n",
		ec_dev->vm_id, st_dev ? ", status service found" : "", allow_write ? "WRITES ENABLED" : "read-only",
		nrng, nwrng);
	dir = debugfs_create_dir("hp_ec", NULL);
	debugfs_create_file("dump", 0400, dir, NULL, &dump_fops);
	debugfs_create_file("rpm", 0400, dir, NULL, &rpm_fops);
	debugfs_create_file("csv", 0400, dir, NULL, &csv_fops);
	if (allow_write) {
		debugfs_create_file("fanmode", 0200, dir, NULL, &fanmode_fops);
		debugfs_create_file("poke", 0200, dir, NULL, &poke_fops);
		debugfs_create_file("restore", 0200, dir, NULL, &restore_fops);
	}
	return 0;
}

static void __exit hp_ec_exit(void)
{
	debugfs_remove_recursive(dir);
	mutex_lock(&ec_lock);
	ec_restore();
	mutex_unlock(&ec_lock);
	if (st_dev)
		put_device(&st_dev->dev);
	if (ec_dev)
		put_device(&ec_dev->dev);
}

module_init(hp_ec_init);
module_exit(hp_ec_exit);
MODULE_LICENSE("GPL");
MODULE_DESCRIPTION("HP OmniBook X N1X EC explorer over FF-A (read-only unless allow_write=1)");
