"""Fail when a homepage illustration, code window or text block runs past the page edge.

The pictures beside the code windows are placed by hand (site/_data/site.json),
so this loads the served home page at common widths and checks every one sits
inside the page. Usage: python check-site-art.py http://localhost:8080/
"""
import os
import sys
from playwright.sync_api import sync_playwright

URL = sys.argv[1] if len(sys.argv) > 1 else 'http://localhost:8080/'
WIDTHS = [390, 768, 1024, 1240, 1280, 1366, 1440, 1536, 1920, 2560]
MARGIN = 8  # each picture keeps at least this many pixels from the edge

MEASURE = """margin => {
  const page = document.documentElement.clientWidth;
  const name = el => el.matches('.show-art') ? el.querySelector('img').getAttribute('src')
    : (el.closest('section').id || 'tools') + (el.matches('.window') ? ' window' : ' text');
  return [...document.querySelectorAll('.show-art, .show .window, .show-copy')].map(el => {
    const box = (el.querySelector('img') || el).getBoundingClientRect();
    return { name: name(el), left: Math.round(box.left), right: Math.round(box.right), page,
             fits: box.left >= margin && box.right <= page - margin };
  });
}"""

problems = []
with sync_playwright() as p:
    # CI runners already have Chrome; CHROME_PATH points at another build.
    path = os.environ.get('CHROME_PATH')
    browser = p.chromium.launch(executable_path=path) if path else p.chromium.launch(channel='chrome')
    for width in WIDTHS:
        page = browser.new_page(viewport={'width': width, 'height': 900})
        page.goto(URL, wait_until='networkidle')
        for art in page.evaluate(MEASURE, MARGIN):
            state = 'ok ' if art['fits'] else 'OFF'
            print(f"{state} {width:>5}px  {art['name']:<26} {art['left']:>5} .. {art['right']:>5} of {art['page']}")
            if not art['fits']:
                problems.append((width, art['name']))
        page.close()
    browser.close()

if problems:
    print(f"\n{len(problems)} item(s) run past the page edge. Move them in _data/site.json.")
    sys.exit(1)
print('\nEvery illustration, window and text block fits inside the page.')
