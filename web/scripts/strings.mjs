// Lists the texts that are still written inside the screens instead of src/locales/en.ts.   npm run strings
import { readFileSync, readdirSync } from "node:fs";
import ts from "typescript";

const files = [...readdirSync("src").map((f) => "src/" + f), ...readdirSync("src/pages").map((f) => "src/pages/" + f)].filter((f) => f.endsWith(".tsx"));
const TEXT_PROPS = new Set(["title", "placeholder", "label", "confirm", "aria-label", "help", "blank", "noun", "text", "h", "l"]);
const words = (s) => /[A-Za-z]{2,}/.test(s);
const all = process.argv.includes("--all");
let total = 0;
for (const f of files) {
  const src = ts.createSourceFile(f, readFileSync(f, "utf8"), ts.ScriptTarget.Latest, true, ts.ScriptKind.TSX);
  const found = [];
  const visit = (n) => {
    if (ts.isJsxText(n) && words(n.text)) found.push(n.text.trim());
    else if ((ts.isJsxAttribute(n) || ts.isPropertyAssignment(n)) && TEXT_PROPS.has(n.name.getText().replace(/"/g, "")) && n.initializer && ts.isStringLiteralLike(n.initializer) && words(n.initializer.text)) found.push(n.initializer.text);
    else if (ts.isJsxExpression(n) && n.expression && ts.isConditionalExpression(n.expression)) for (const x of [n.expression.whenTrue, n.expression.whenFalse]) if (ts.isStringLiteralLike(x) && words(x.text) && !ts.isJsxAttribute(n.parent)) found.push(x.text);
    ts.forEachChild(n, visit);
  };
  visit(src);
  total += found.length;
  console.log(String(found.length).padStart(5), f);
  if (all) for (const x of found) console.log("        " + x.replace(/\s+/g, " "));
}
const en = readFileSync("src/locales/en.ts", "utf8");
console.log(String(total).padStart(5), "texts still inside screens;", (en.match(/"[a-zA-Z]+\.\w+":/g) ?? []).length, "texts in src/locales/en.ts");
