"""Generate the offline arcade data from https://github.com/mamedev/mame/releases/tag/mame0289 (mame0289lx.zip).

arcade-chips.gz identifies a set by its chips. arcade-parts.gz lists the chips that sets share with others and
that MAME looks for in separate ZIPs: the ROMs of devices and of the default BIOS. Each line holds the chips as
zip/name:size:sha1 joined by |, a tab, and the drivers that need exactly those.
arcade-driving.txt lists sets with a paddle and pedals, including sets with a selectable BIOS.
"""
import gzip
import hashlib
from pathlib import Path
import sys
import xml.etree.ElementTree as ET
import zipfile

source = Path(sys.argv[1])
if hashlib.sha256(source.read_bytes()).hexdigest() != 'd5d8f40223aef8afddbb846c003402d4e348d07d3a867e6686267895ddbd2817':
    sys.exit('Expected the official MAME 0.289 list XML ZIP')
data = Path(__file__).resolve().parents[1] / 'core/src/data'
rows = []
driving = []
roms, bios, parents, arcade = {}, {}, {}, []


def required(machine):
    sets = machine.findall('biosset')
    # MAME starts with the first BIOS when none is marked as the default.
    default = next((s.get('name') for s in sets if s.get('default') == 'yes'), sets[0].get('name') if sets else None)
    return [(r.get('name'), r.get('size'), r.get('sha1')) for r in machine.findall('rom')
            if r.get('optional') != 'yes' and r.get('status') != 'nodump' and r.get('bios') in (None, default)]


def write(name, lines):
    out = data / name
    out.write_bytes(gzip.compress(('\n'.join(sorted(lines))+'\n').encode('ascii'), mtime=0))
    print(name, len(lines), out.stat().st_size)


with zipfile.ZipFile(source) as archive, archive.open('mame0289.xml') as xml:
    for _, m in ET.iterparse(xml):
        if m.tag != 'machine':
            continue
        name = m.get('name')
        device, bios_set = m.get('isdevice') == 'yes', m.get('isbios') == 'yes'
        if device or bios_set:
            roms[name] = required(m)
            if bios_set:
                bios[name] = {r.get('sha1'): r.get('name') for r in m.findall('rom') if r.get('sha1')}
        if (m.get('runnable') != 'no' and not bios_set and not device
                and m.find('disk') is None and m.find('input') is not None
                and m.find('input').get('coins')):
            arcade.append((name, m.get('romof'), required(m), [d.get('name') for d in m.findall('device_ref')]))
            controls = {control.get('type') for control in m.findall('input/control')}
            if {'paddle', 'pedal'} <= controls:
                driving.append(name)
            if m.find('biosset') is None:
                chips = {r.get('sha1') for r in m.findall('rom') if r.get('optional') != 'yes' and r.get('status') != 'nodump'}
                if chips and None not in chips:
                    signature = hashlib.sha256(''.join(sorted(chips)).encode('ascii')).hexdigest()
                    rows.append(signature + ' ' + name)
        parent = m.get('romof')
        if parent and not bios_set:
            parents[name] = parent
        m.clear()

needs = {}
for name, parent, own, references in arcade:
    # A clone names its parent, which names the BIOS.
    while parent and parent not in bios:
        parent = parents.get(parent)
    parts = {(reference, *rom) for reference in references for rom in roms.get(reference, [])}
    if parent:
        parts |= {(parent, bios[parent][rom[2]], *rom[1:]) for rom in own if rom[2] in bios[parent]}
    parts = sorted(p for p in parts if p[3])
    if parts:
        key = '|'.join(f'{zip_name}/{rom}:{size}:{sha1}' for zip_name, rom, size, sha1 in parts)
        needs.setdefault(key, []).append(name)
write('arcade-chips.gz', rows)
write('arcade-parts.gz', [key + '\t' + ' '.join(sorted(names)) for key, names in needs.items()])
(data / 'arcade-driving.txt').write_text('\n'.join(sorted(driving)) + '\n', encoding='ascii')
