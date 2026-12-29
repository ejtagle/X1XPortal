import struct

path = r"C:\Program Files\Google\Chrome\Application\159.0.8154.113\WidevineCdm\_platform_specific\win_x64\widevinecdm.dll"
d = open(path, "rb").read()

def r2o(rva):
    # .rdata va 0x788000 raw 0x786a00
    if 0x788000 <= rva < 0x788000 + 0xe33c90:
        return 0x786a00 + (rva - 0x788000)
    return None

g_off = r2o(0x7a51a0)
glob = struct.unpack_from("<I", d, g_off)[0]
print("global", hex(glob))
tbl = g_off + 4

def target(idx):
    o = tbl + 4 * idx
    rel = struct.unpack_from("<i", d, o)[0]
    return 0x180000000 + 0x7a51a0 + 4 + 4 * idx + rel   # rsi assumed = table base? (base = rva tbl)

# assume rsi = 0x1807a51a4 (table base)
base = 0x180000000 + 0x7a51a4
for i in range(0x14d):
    rel = struct.unpack_from("<i", d, tbl + 4 * i)[0]
    t = base + rel
    if t == 0x180229666:
        print("idx", i, "state(=eax)", hex((i - glob) & 0xffffffff), "-> 0x180229666")
        # print nearby targets
for i in [0, 1, 2, 9, 0x10c]:
    rel = struct.unpack_from("<i", d, tbl + 4 * i)[0]
    print(i, hex((base + rel) & 0xffffffffffffffff))
print("state for idx", hex((0 - glob) & 0xffffffff))
