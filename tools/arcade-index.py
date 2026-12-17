"""Generate offline chip signatures from https://github.com/mamedev/mame/releases/tag/mame0289 (mame0289lx.zip)."""
import gzip
import hashlib
from pathlib import Path
import sys
import xml.etree.ElementTree as ET
import zipfile

source = Path(sys.argv[1])
if hashlib.sha256(source.read_bytes()).hexdigest() != 'd5d8f40223aef8afddbb846c003402d4e348d07d3a867e6686267895ddbd2817':
    sys.exit('Expected the official MAME 0.289 list XML ZIP')
rows = []
with zipfile.ZipFile(source) as archive, archive.open('mame0289.xml') as xml:
    for _, m in ET.iterparse(xml):
        if m.tag != 'machine':
            continue
        if (m.get('runnable') != 'no' and m.get('isbios') != 'yes' and m.get('isdevice') != 'yes'
                and m.find('disk') is None and m.find('input') is not None
                and m.find('input').get('coins') and m.find('biosset') is None):
            chips = {r.get('sha1') for r in m.findall('rom') if r.get('optional') != 'yes' and r.get('status') != 'nodump'}
            if chips and None not in chips:
                signature = hashlib.sha256(''.join(sorted(chips)).encode('ascii')).hexdigest()
                rows.append(signature + ' ' + m.get('name'))
        m.clear()
out = Path(__file__).resolve().parents[1] / 'core/src/data/arcade-chips.gz'
out.write_bytes(gzip.compress(('\n'.join(sorted(rows))+'\n').encode('ascii'),mtime=0))
print(len(rows), out.stat().st_size)
