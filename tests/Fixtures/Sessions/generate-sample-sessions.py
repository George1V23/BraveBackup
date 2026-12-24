"""Writes two synthetic native session files (SNSS v3) for manual Sync & Merge testing of the Sessions comparison.
Same wire encoding as generate-v3.cpp (command ids from pinned Chromium definitions); no real browsing data.
Output: tests/Fixtures/SampleBraveSessions/{A,B}/Sessions/Session_1, which tests/Manual/SampleDataGenerator turns into
Backups/Sessions-A.bravebackup and Backups/Sessions-B.bravebackup. The cases covered are listed in SampleBrave/README.md.
"""
import struct
from pathlib import Path

def pickle(*parts):
    body = b''.join(parts)
    return struct.pack('<I', len(body)) + body

def pad(b): return b + b'\0' * (-len(b) % 4)
def i32(v): return struct.pack('<i', v)
def text(s): b = s.encode(); return pad(i32(len(b)) + b)
def text16(s): b = s.encode('utf-16-le'); return pad(i32(len(b) // 2) + b)

class Session:
    def __init__(self): self.f = struct.pack('<Ii', 0x53534E53, 3); self.tab = 100; self.groups = {}
    def cmd(self, cid, data=b''): self.f += struct.pack('<H', len(data) + 1) + bytes([cid]) + data
    def window(self, wid, wtype): self.cmd(9, i32(wid) + i32(wtype))
    def group(self, key, title=None, color=0, collapsed=False):
        self.groups[key] = (0x0A0B0C0D00000000 + len(self.groups) + 1, 0x1111111100000000 + sum(map(ord, key)))
        if title is not None:   # no metadata command = a group the source stored without title/colour
            hi, lo = self.groups[key]
            self.cmd(27, pickle(struct.pack('<QQ', hi, lo), text16(title), struct.pack('<I', color), bytes([int(collapsed), 0, 0, 0])))
    def add(self, wid, index, url, title, pinned=False, group=None):
        self.tab += 1; t = self.tab
        self.cmd(0, i32(wid) + i32(t)); self.cmd(2, i32(t) + i32(index))
        self.cmd(6, pickle(i32(t) + i32(0) + text(url) + text16(title) + text('') + i32(0) + i32(0) + text('') + i32(0) + text('') + bytes([0, 0, 0, 0]) +
                           struct.pack('<q', 0) + text16('') + i32(200) + i32(0) + i32(0) + struct.pack('<qqq', -1, -1, -1) + i32(0)))
        self.cmd(7, i32(t) + i32(0))
        if pinned: self.cmd(12, i32(t) + bytes([1, 0, 0, 0]))
        if group: hi, lo = self.groups[group]; self.cmd(25, i32(t) + i32(0) + struct.pack('<QQ', hi, lo) + bytes([1, 0, 0, 0, 0, 0, 0, 0]))
        return t
    def select(self, wid, index): self.cmd(8, i32(wid) + i32(index))
    def active(self, wid): self.cmd(20, i32(wid))

def build_a():
    s = Session()
    # Window 1: pinned tabs, two groups (one collapsed), loose tabs, one tab only here
    s.window(1, 0); s.group('work', 'Work', 1); s.group('read', 'Reading', 4, True)
    s.add(1, 0, 'https://mail.example.test/', 'Mail', pinned=True)
    s.add(1, 1, 'https://calendar.example.test/', 'Calendar', pinned=True)
    s.add(1, 2, 'https://docs.example.test/', 'Docs', group='work')
    s.add(1, 3, 'https://tracker.example.test/', 'Tracker', group='work')
    s.add(1, 4, 'https://wiki.example.test/', 'Wiki', group='work')
    s.add(1, 5, 'https://news.example.test/', 'News', group='read')
    s.add(1, 6, 'https://blog.example.test/', 'Blog', group='read')
    s.add(1, 7, 'https://search.example.test/', 'Search')
    s.add(1, 8, 'https://shop.example.test/', 'Shop - basket')
    s.add(1, 9, 'https://only-a.example.test/', 'Only in A')
    s.select(1, 2)
    # Window 2: identical tabs plus a group that is renamed on the other side
    s.window(2, 0); s.group('travel', 'Travel', 6)
    s.add(2, 0, 'https://videos.example.test/', 'Videos')
    s.add(2, 1, 'https://music.example.test/', 'Music')
    s.add(2, 2, 'https://flights.example.test/', 'Flights', group='travel')
    s.add(2, 3, 'https://hotels.example.test/', 'Hotels', group='travel')
    s.select(2, 0)
    # Window 3: popup; window 4: app window
    s.window(3, 1); s.add(3, 0, 'https://chat.example.test/', 'Chat popup'); s.select(3, 0)
    s.window(4, 2); s.add(4, 0, 'https://notes.example.test/', 'Notes app'); s.select(4, 0)
    # Window 5: two groups with the same title and colour in one window (B has only the first); window 6: the same title and colour again in another window
    s.window(5, 0); s.group('dupe1', 'Dupe', 3); s.group('dupe2', 'Dupe', 3)
    s.add(5, 0, 'https://d1.example.test/', 'D1', group='dupe1'); s.add(5, 1, 'https://d2.example.test/', 'D2', group='dupe1')
    s.add(5, 2, 'https://d3.example.test/', 'D3', group='dupe2'); s.add(5, 3, 'https://d4.example.test/', 'D4', group='dupe2'); s.select(5, 0)
    s.window(6, 0); s.group('dupe3', 'Dupe', 3); s.add(6, 0, 'https://e1.example.test/', 'E1', group='dupe3'); s.add(6, 1, 'https://e2.example.test/', 'E2', group='dupe3'); s.select(6, 0)
    # Window 7: only here, holding a group without stored title/colour and a tab without title
    s.window(7, 0); s.group('plain'); s.add(7, 0, 'https://untitled.example.test/', '', group='plain'); s.add(7, 1, 'https://lonely.example.test/', 'Lonely'); s.select(7, 1)
    s.active(1); s.cmd(255)   # initial-state marker: the file counts as fully persisted
    return s.f

def build_b():
    s = Session()
    # Window 1: Calendar replaced by Chat (pinned), Wiki missing, Reports added, Reading changed colour and not collapsed
    s.window(1, 0); s.group('work', 'Work', 1); s.group('read', 'Reading', 2, False)
    s.add(1, 0, 'https://mail.example.test/', 'Mail', pinned=True)
    s.add(1, 1, 'https://chat.example.test/', 'Chat', pinned=True)
    s.add(1, 2, 'https://docs.example.test/', 'Docs', group='work')
    s.add(1, 3, 'https://tracker.example.test/', 'Tracker', group='work')
    s.add(1, 4, 'https://reports.example.test/', 'Reports', group='work')
    s.add(1, 5, 'https://news.example.test/', 'News', group='read')
    s.add(1, 6, 'https://blog.example.test/', 'Blog', group='read')
    s.add(1, 7, 'https://search.example.test/', 'Search')
    s.add(1, 8, 'https://shop.example.test/', 'Shop - deals')       # same address, another title
    s.add(1, 9, 'https://only-b.example.test/', 'Only in B')
    s.select(1, 0)
    # Window 2: group renamed Trip and holds Flights only; Hotels is loose; Videos/Music identical
    s.window(2, 0); s.group('travel', 'Trip', 6)
    s.add(2, 0, 'https://videos.example.test/', 'Videos')
    s.add(2, 1, 'https://music.example.test/', 'Music')
    s.add(2, 2, 'https://flights.example.test/', 'Flights', group='travel')
    s.add(2, 3, 'https://hotels.example.test/', 'Hotels')
    s.select(2, 0)
    # Window 3: the same popup; no app window; window 4 is only here (devtools-sized popup type 4 = app popup)
    s.window(3, 1); s.add(3, 0, 'https://chat.example.test/', 'Chat popup'); s.select(3, 0)
    s.window(4, 4); s.add(4, 0, 'https://only-b-app.example.test/', 'App popup only in B'); s.select(4, 0)
    s.window(5, 0); s.group('dupe1', 'Dupe', 3)
    s.add(5, 0, 'https://d1.example.test/', 'D1', group='dupe1'); s.add(5, 1, 'https://d2.example.test/', 'D2', group='dupe1'); s.select(5, 0)
    s.window(6, 0); s.group('dupe3', 'Dupe', 3); s.add(6, 0, 'https://e1.example.test/', 'E1', group='dupe3'); s.add(6, 1, 'https://e2.example.test/', 'E2', group='dupe3'); s.select(6, 0)
    s.active(2); s.cmd(255)   # initial-state marker: the file counts as fully persisted
    return s.f

root = Path(__file__).resolve().parents[1] / 'SampleBraveSessions'
for name, data in (('A', build_a()), ('B', build_b())):
    folder = root / name / 'Sessions'; folder.mkdir(parents=True, exist_ok=True)
    (folder / 'Session_1').write_bytes(data)
print('Wrote', root)
