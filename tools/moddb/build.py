#!/usr/bin/env python3
"""Arma la descripción de ModDB lista para pegar en el botón "source code" del editor.

    python3 tools/moddb/build.py              # escribe moddb-description.html
    python3 tools/moddb/build.py --preview    # además moddb-preview.html, para mirarla
    python3 tools/moddb/build.py --check      # no escribe: falla si el .html quedó viejo

Por qué existe. ModDB guarda la descripción como HTML, pero su sanitizador saca los <style>
y la página no trae CSS para clases nuestras: lo único que llega al lector son los estilos
EN LÍNEA. Escritos a mano serían un centenar de style="..." repetidos adentro del texto.
Acá el texto vive limpio en moddb-description.src.html, los estilos en description.css, y
este script los vuelca a cada elemento, igual que se arma un mail en HTML.

Qué sobrevive al guardado está MEDIDO, no supuesto (13-dic-2026, contra el código de
github.com/anegostudios/vsmoddb): el editor es TinyMCE 5.10.9 con el esquema por default,
el servidor pasa htmLawed 1.2.18 con safe=1, y la página permite style="" por CSP. De ahí
salen las reglas que este script hace cumplir:

  - Ningún comentario HTML en la salida: htmLawed los escapa y quedan como TEXTO visible.
  - Ningún elemento vacío: TinyMCE los borra al guardar (un <span> sólo decorativo
    desaparece), así que un adorno tiene que llevar un carácter adentro.
  - Sólo las etiquetas de TAGS_OK, que son las que se probaron de punta a punta.
  - La columna de la base es un TEXT: 65 535 bytes después de sanitizar, o no guarda.

Sin dependencias: sólo la biblioteca estándar, para que corra igual en las dos máquinas.
"""

from __future__ import annotations

import argparse
import re
import sys
from html.entities import codepoint2name
from html.parser import HTMLParser
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
SOURCE = ROOT / "moddb-description.src.html"
STYLES = Path(__file__).resolve().parent / "description.css"
OUTPUT = ROOT / "moddb-description.html"
PREVIEW = ROOT / "moddb-preview.html"

# Límite de la columna assets.text de ModDB (edit-mod.php rechaza el guardado si se pasa).
LIMIT_BYTES = 65535

# Etiquetas probadas contra TinyMCE + htmLawed. Agregar una es una decisión: hay que
# pasarla por el editor de verdad antes de sumarla acá.
TAGS_OK = {
    "div", "p", "h2", "h3", "ul", "ol", "li", "strong", "em", "code", "kbd", "a", "span",
    "table", "thead", "tbody", "tr", "th", "td", "br", "hr",
}
VOID = {"br", "hr"}
BLOCK = {"div", "p", "h2", "h3", "ul", "ol", "li", "table", "thead", "tbody", "tr", "th", "td", "hr"}


class BuildError(Exception):
    pass


# --------------------------------------------------------------------------- árbol


class Node:
    __slots__ = ("tag", "attrs", "children", "parent", "line")

    def __init__(self, tag: str, attrs: dict[str, str], parent: "Node | None", line: int):
        self.tag = tag
        self.attrs = attrs
        self.children: list[Node | str] = []
        self.parent = parent
        self.line = line

    @property
    def classes(self) -> list[str]:
        return self.attrs.get("class", "").split()

    def elements(self) -> list["Node"]:
        return [c for c in self.children if isinstance(c, Node)]

    def walk(self):
        for child in self.elements():
            yield child
            yield from child.walk()


class TreeBuilder(HTMLParser):
    """html.parser no arma árbol ni valida: lo hacemos acá, y un cierre que no coincide es
    un error con número de línea en vez de un HTML torcido que TinyMCE "arregla" a su modo."""

    def __init__(self):
        super().__init__(convert_charrefs=True)
        self.root = Node("#root", {}, None, 0)
        self.current = self.root

    def handle_starttag(self, tag, attrs):
        line = self.getpos()[0]
        if tag not in TAGS_OK:
            raise BuildError(f"línea {line}: <{tag}> no está en TAGS_OK (no se probó contra el editor de ModDB)")
        node = Node(tag, {k: (v or "") for k, v in attrs}, self.current, line)
        self.current.children.append(node)
        if tag not in VOID:
            self.current = node

    def handle_startendtag(self, tag, attrs):
        self.handle_starttag(tag, attrs)
        if tag not in VOID:
            self.handle_endtag(tag)

    def handle_endtag(self, tag):
        line = self.getpos()[0]
        if tag in VOID:
            return
        if self.current.tag != tag:
            raise BuildError(
                f"línea {line}: </{tag}> cierra un <{self.current.tag}> abierto en la línea {self.current.line}"
            )
        self.current = self.current.parent

    def handle_data(self, data):
        self.current.children.append(data)

    def handle_comment(self, data):
        pass  # las notas de la fuente; a la página no puede ir ninguno

    def close(self):
        super().close()
        if self.current is not self.root:
            raise BuildError(f"<{self.current.tag}> de la línea {self.current.line} quedó sin cerrar")


def parse_html(text: str) -> Node:
    builder = TreeBuilder()
    builder.feed(text)
    builder.close()
    return builder.root


# --------------------------------------------------------------------------- CSS

COMPOUND = re.compile(r"^(?P<tag>[a-z][a-z0-9]*|\*)?(?P<rest>(?:\.[\w-]+|:[\w-]+(?:\([^)]*\))?)*)$")
PSEUDO = re.compile(r":([\w-]+)(?:\(([^)]*)\))?")


class Selector:
    """Subconjunto que alcanza para esto: etiqueta, .clase, :first-child, :last-child,
    :nth-child(odd|even|N), y los combinadores descendiente (espacio) e hijo (>)."""

    def __init__(self, text: str, order: int):
        self.text = text
        self.order = order
        self.parts: list[tuple[str | None, list[str], list[tuple[str, str | None]]]] = []
        self.combinators: list[str] = []  # entre parts[i] y parts[i+1]: " " o ">"
        tokens = text.replace(">", " > ").split()
        pending = " "
        for token in tokens:
            if token == ">":
                pending = ">"
                continue
            m = COMPOUND.match(token)
            if not m or not token:
                raise BuildError(f"selector no soportado: «{text}»")
            tag = m.group("tag")
            rest = m.group("rest")
            classes = re.findall(r"\.([\w-]+)", rest)
            pseudos = PSEUDO.findall(rest)
            for name, arg in pseudos:
                if name not in ("first-child", "last-child", "nth-child"):
                    raise BuildError(f"pseudoclase no soportada en «{text}»: :{name}")
                if name == "nth-child" and not (arg in ("odd", "even") or arg.isdigit()):
                    raise BuildError(f"nth-child sólo acepta odd, even o un número: «{text}»")
            if self.parts:
                self.combinators.append(pending)
            self.parts.append((None if tag in (None, "*") else tag, classes, pseudos))
            pending = " "
        if not self.parts:
            raise BuildError(f"selector vacío: «{text}»")
        self.specificity = (
            sum(len(c) + len(p) for _, c, p in self.parts),
            sum(1 for t, _, _ in self.parts if t),
        )

    @staticmethod
    def _match_compound(node: Node, part) -> bool:
        tag, classes, pseudos = part
        if tag and node.tag != tag:
            return False
        have = node.classes
        if any(c not in have for c in classes):
            return False
        if pseudos:
            siblings = node.parent.elements()
            index = next(i for i, s in enumerate(siblings) if s is node) + 1
            for name, arg in pseudos:
                if name == "first-child" and index != 1:
                    return False
                if name == "last-child" and index != len(siblings):
                    return False
                if name == "nth-child":
                    if arg == "odd" and index % 2 != 1:
                        return False
                    if arg == "even" and index % 2 != 0:
                        return False
                    if arg.isdigit() and index != int(arg):
                        return False
        return True

    def matches(self, node: Node, upto: int | None = None) -> bool:
        i = len(self.parts) - 1 if upto is None else upto
        if not self._match_compound(node, self.parts[i]):
            return False
        if i == 0:
            return True
        combinator = self.combinators[i - 1]
        ancestor = node.parent
        if combinator == ">":
            return ancestor is not None and ancestor.tag != "#root" and self.matches(ancestor, i - 1)
        while ancestor is not None and ancestor.tag != "#root":
            if self.matches(ancestor, i - 1):
                return True
            ancestor = ancestor.parent
        return False


def parse_declarations(text: str, where: str) -> list[tuple[str, str]]:
    out = []
    for chunk in text.split(";"):
        chunk = chunk.strip()
        if not chunk:
            continue
        if ":" not in chunk:
            raise BuildError(f"declaración sin «:» en {where}: «{chunk}»")
        prop, value = chunk.split(":", 1)
        prop, value = prop.strip().lower(), " ".join(value.split())
        if "!important" in value:
            raise BuildError(f"!important no está soportado ({where}): el orden de las reglas alcanza")
        # htmLawed reemplaza por un espacio toda barra invertida y todo «/*» adentro de un
        # style, y saca la palabra «expression»; las comillas dobles cortarían el atributo.
        if "\\" in value or "/*" in value or '"' in value or "expression" in value.lower():
            raise BuildError(f"valor que el sanitizador de ModDB rompe ({where}): «{chunk}»")
        out.append((prop, value))
    return out


def parse_css(text: str) -> list[tuple[Selector, list[tuple[str, str]]]]:
    text = re.sub(r"/\*.*?\*/", "", text, flags=re.S)
    rules = []
    order = 0
    for block in text.split("}"):
        if not block.strip():
            continue
        if "{" not in block:
            raise BuildError(f"regla CSS mal formada cerca de «{block.strip()[:40]}»")
        selectors, body = block.split("{", 1)
        declarations = parse_declarations(body, f"la regla «{selectors.strip()}»")
        for selector in selectors.split(","):
            order += 1
            rules.append((Selector(selector.strip(), order), declarations))
    return rules


def inline_styles(root: Node, rules) -> list[str]:
    """Vuelca las reglas a style="" respetando la cascada: gana la más específica y, a
    igual especificidad, la que está más abajo; el style="" propio del elemento le gana a
    todas. Devuelve los selectores que no tocaron nada (casi siempre un typo)."""
    used = set()
    for node in root.walk():
        matched = [(sel, decls) for sel, decls in rules if sel.matches(node)]
        used.update(sel.text for sel, _ in matched)
        matched.sort(key=lambda m: (m[0].specificity, m[0].order))
        style: dict[str, str] = {}
        own = parse_declarations(node.attrs.get("style", ""), f"el style de <{node.tag}> en la línea {node.line}")
        for decls in [d for _, d in matched] + [own]:
            for prop, value in decls:
                style.pop(prop, None)  # al final: una abreviada posterior tiene que pisar a la larga
                style[prop] = value
        if style:
            # Mismo formato en que TinyMCE reescribe los estilos al guardar, así lo que se
            # pega y lo que queda publicado se parecen y el tamaño medido acá es el real.
            node.attrs["style"] = " ".join(f"{p}: {v};" for p, v in style.items())
        else:
            node.attrs.pop("style", None)
    return [sel.text for sel, _ in rules if sel.text not in used]


# --------------------------------------------------------------------------- salida


def escape_text(text: str) -> str:
    return text.replace("&", "&amp;").replace("<", "&lt;").replace(">", "&gt;").replace("\u00a0", "&nbsp;")


def escape_attr(text: str) -> str:
    return text.replace("&", "&amp;").replace('"', "&quot;").replace("<", "&lt;").replace(">", "&gt;")


def serialize(node: Node, out: list[str]) -> None:
    for child in node.children:
        if isinstance(child, str):
            if child.strip() or not _between_blocks(node, child):
                out.append(escape_text(child))
            continue
        # Las clases son nuestras: sólo eligen estilos y la página no tiene CSS para ellas.
        attrs = {k: v for k, v in child.attrs.items() if k not in ("class", "style")}
        if "style" in child.attrs:
            attrs["style"] = child.attrs["style"]
        out.append("<" + child.tag + "".join(f' {k}="{escape_attr(v)}"' for k, v in attrs.items()) + ">")
        if child.tag in VOID:
            out.append("\n")
            continue
        container = child.tag in ("div", "ul", "ol", "table", "thead", "tbody", "tr")
        if container and child.elements() and child.elements()[0].tag in BLOCK:
            out.append("\n")
        serialize(child, out)
        out.append(f"</{child.tag}>")
        if child.tag in BLOCK:
            out.append("\n")


def _between_blocks(parent: Node, text: str) -> bool:
    """El espacio en blanco entre bloques es sólo sangría de la fuente. Entre elementos en
    línea no: ahí separa palabras y se conserva."""
    if parent.tag in ("ul", "ol", "table", "thead", "tbody", "tr"):
        return True
    return parent.tag in ("#root", "div") and any(e.tag in BLOCK for e in parent.elements())


def check_tree(root: Node) -> None:
    for node in root.walk():
        if node.tag in VOID:
            continue
        if not "".join(_texts(node)).strip(" \t\r\n"):
            raise BuildError(
                f"línea {node.line}: <{node.tag}> no tiene texto adentro y TinyMCE lo va a borrar al guardar"
            )
        if node.tag == "a":
            href = node.attrs.get("href", "")
            if not href.startswith("https://"):
                raise BuildError(f"línea {node.line}: el link tiene que ser https:// absoluto, no «{href}»")


def _texts(node: Node):
    for child in node.children:
        if isinstance(child, str):
            yield child
        else:
            yield from _texts(child)


def stored_size(markup: str) -> int:
    """Bytes que manda el editor al guardar: TinyMCE escribe con nombre las entidades de
    HTML 4 (— pasa a &mdash;, → a &rarr;). Es una cota superior de lo que queda en la base,
    porque el servidor las vuelve a pasar a UTF-8 (medido: 31 454 enviados, 31 345 guardados)."""
    total = 0
    for ch in markup:
        code = ord(ch)
        if code > 127 and code in codepoint2name:
            total += len(codepoint2name[code]) + 2
        else:
            total += len(ch.encode("utf-8"))
    return total


def build() -> str:
    root = parse_html(SOURCE.read_text(encoding="utf-8"))
    rules = parse_css(STYLES.read_text(encoding="utf-8"))
    check_tree(root)
    unused = inline_styles(root, rules)
    if unused:
        raise BuildError("reglas de description.css que no aplican a nada: " + ", ".join(unused))
    out: list[str] = []
    serialize(root, out)
    markup = "".join(out).strip() + "\n"
    if "<!--" in markup:
        raise BuildError("quedó un comentario HTML en la salida")
    return markup


PREVIEW_SHELL = """<!DOCTYPE html>
<html lang="en">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1">
<title>Vista previa — descripción de ModDB</title>
<!-- Los estilos de base, por si se abre sin red. El <link> de abajo trae los del sitio de
     verdad y les gana: lo que se ve con red es lo que va a mostrar ModDB. -->
<style>
* { margin: 0; padding: 0; box-sizing: border-box; }
body { background: #80786e; font-family: "Roboto", "Helvetica Neue", Helvetica, Arial, sans-serif; color: #333; font-size: 16px; line-height: 1.2; }
.content { margin: 1em; }
.innercontent { background: hsl(42 100% 98%); }
.padded { padding: 1em; }
p:not(:last-child) { margin-bottom: .5em; }
a { color: #3d6594; }
li { margin-left: 1em; }
code { word-wrap: break-word; font-family: 'Courier New', Courier, monospace; }
</style>
<link rel="stylesheet" href="https://mods.vintagestory.at/web/css/style.css">
</head>
<body>
<div class="content">
<main class="innercontent padded">
<div class="edit-asset mod-published">
<h2><span>Mods</span> / <span>GamepadCompanionVS</span> <span style="font-weight: normal; font-size: .6em; color: #6f6f6f;">— vista previa local, no es la página</span></h2>
<div class="tab-container">
<div class="tab-content description">
<div style="clear:both;"><br></div>
@@DESCRIPCION@@<div style="clear:both;"></div>
</div>
</div>
</div>
</main>
</div>
</body>
</html>
"""


def main() -> int:
    parser = argparse.ArgumentParser(description="Arma moddb-description.html a partir de la fuente.")
    parser.add_argument("--preview", action="store_true", help="escribe también moddb-preview.html")
    parser.add_argument("--check", action="store_true", help="no escribe; falla si el .html no está al día")
    args = parser.parse_args()
    try:
        markup = build()
    except BuildError as error:
        print(f"error: {error}", file=sys.stderr)
        return 1

    size = stored_size(markup)
    if size > LIMIT_BYTES:
        print(f"error: {size} bytes una vez guardada; ModDB corta en {LIMIT_BYTES}", file=sys.stderr)
        return 1

    rel = OUTPUT.relative_to(ROOT)
    if args.check:
        current = OUTPUT.read_text(encoding="utf-8") if OUTPUT.exists() else ""
        if current != markup:
            print(f"error: {rel} está viejo; corré tools/moddb/build.py", file=sys.stderr)
            return 1
        print(f"{rel} está al día ({size} de {LIMIT_BYTES} bytes)")
        return 0

    OUTPUT.write_text(markup, encoding="utf-8")
    print(f"{rel}: {size} de {LIMIT_BYTES} bytes ({size * 100 // LIMIT_BYTES} %)")
    if args.preview:
        PREVIEW.write_text(PREVIEW_SHELL.replace("@@DESCRIPCION@@", markup), encoding="utf-8")
        print(f"{PREVIEW.relative_to(ROOT)}: abrilo en el navegador")
    return 0


if __name__ == "__main__":
    sys.exit(main())
