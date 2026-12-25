// Korrekturen an CodeWalker, die das Tool braucht. vendor/CodeWalker ist ein Submodul des Originals – eigene Änderungen
// darin kämen nicht mit ins Release. Deshalb spielt jeder Backend-Build sie ein (schon eingespielt = nichts zu tun).
const fs = require('fs');
const path = require('path');

const PATCHES = [{
  file: 'CodeWalker.Core/GameFiles/Resources/Bounds.cs',
  edits: [
    // Kasten in einer Kollision: gespeichert sind nur 4 der 8 Ecken, bei gedrehten Kästen fehlte ein Teil der Ausdehnung
    [`                return Vector3.Min(Vector3.Min(Vector3.Min(Vertex1, Vertex2), Vertex3), Vertex4);
            }
        }
        public override Vector3 BoxMax
        {
            get
            {
                return Vector3.Max(Vector3.Max(Vector3.Max(Vertex1, Vertex2), Vertex3), Vertex4);
            }
        }
`, `                //GTA Tool: only 4 of the 8 corners are stored - the opposite ones count too (rotated boxes)
                return Vector3.Min(CornersMin, 2.0f * Position - CornersMax);
            }
        }
        public override Vector3 BoxMax
        {
            get
            {
                return Vector3.Max(CornersMax, 2.0f * Position - CornersMin);
            }
        }
        private Vector3 CornersMin => Vector3.Min(Vector3.Min(Vector3.Min(Vertex1, Vertex2), Vertex3), Vertex4);
        private Vector3 CornersMax => Vector3.Max(Vector3.Max(Vector3.Max(Vertex1, Vertex2), Vertex3), Vertex4);
`],
    // Völlig flache Netze (z. B. ein Boden) brauchen etwas Dicke
    [`                max = Vector3.Max(max, item.Max);
            }
            var cen = (min + max) * 0.5f;
            bvh.BoundingBoxMin`, `                max = Vector3.Max(max, item.Max);
            }
            if (iteml.Count > 0) //GTA Tool: completely flat meshes need some thickness, otherwise the quantum is 0
            {
                var pad = Vector3.Max(new Vector3(0.005f) - (max - min) * 0.5f, Vector3.Zero);
                min -= pad;
                max += pad;
            }
            var cen = (min + max) * 0.5f;
            bvh.BoundingBoxMin`],
  ],
}];

module.exports = function patchCodeWalker(root = path.join(__dirname, '..', 'vendor', 'CodeWalker')) {
  for (const p of PATCHES) {
    const file = path.join(root, p.file);
    const src = fs.readFileSync(file, 'utf8');
    const crlf = src.includes('\r\n');
    let s = src.replace(/\r\n/g, '\n');
    for (const [from, to] of p.edits) {
      if (s.includes(to)) continue;
      if (s.split(from).length !== 2) throw new Error(`CodeWalker-Korrektur passt nicht mehr: ${p.file}`);
      s = s.replace(from, () => to);
    }
    const out = crlf ? s.replace(/\n/g, '\r\n') : s;
    if (out !== src) { fs.writeFileSync(file, out); console.log(`> CodeWalker angepasst: ${p.file}`); }
  }
};
