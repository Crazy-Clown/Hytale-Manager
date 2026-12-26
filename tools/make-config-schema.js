// Makes src/HytaleManager/config-schema.json: what the Game Settings page knows about config.json and a world's config.json.
// The server describes them itself. In a folder with a copy of the server (not one in use):
//   java -jar HytaleServer.jar --assets <Assets.zip> --generate-config-schema <folder>
//   node tools/make-config-schema.js <folder>/Schema src/HytaleManager/config-schema.json
const fs = require('fs');
const [, , dir, target] = process.argv;
const files = {};
const read = name => files[name] ??= JSON.parse(fs.readFileSync(`${dir}/${name}`, 'utf8'));
const resolve = (s, file) => {
  while (s.$ref) {
    const [name, path] = s.$ref.split('#');
    file = name || file;
    const { $ref, ...own } = s;
    s = { ...path.split('/').filter(Boolean).reduce((o, k) => o[k], read(file)), ...own };
  }
  const real = s.anyOf?.filter(a => a.type !== 'null'); // "this or null"
  if (real?.length === 1 && s.anyOf.length > 1) {
    const { anyOf, ...own } = s;
    const [inner, innerFile] = resolve(real[0], file);
    return [{ ...inner, ...own }, innerFile];
  }
  return [s, file];
};
// Numbers that may also be written as a text, such as "Infinity".
const real = s => s.anyOf?.some(a => a.hytale?.type === 'Number' || a.type === 'number');
const clean = text => text?.replace(/\*\*|\*(?=\w)|(?<=\w)\*/g, '').trim() || undefined;

function field(name, raw, from, depth) {
  const [s, file] = resolve(raw, from);
  const type = [].concat(s.type ?? []).find(t => t !== 'null');
  const f = { Name: name, Kind: 'Json', Description: clean(s.markdownDescription ?? s.description), Default: s.default, Min: s.minimum, Max: s.maximum };
  if (s.hytaleSchemaTypeField && depth < 3) {
    f.Kind = 'Variant';
    f.Key = s.hytaleSchemaTypeField.property;
    f.Default = s.hytaleSchemaTypeField.defaultValue;
    f.Options = s.hytaleSchemaTypeField.values;
    f.Variants = Object.fromEntries(s.anyOf.map((v, i) => [f.Options[i], fields(v, file, depth + 1).filter(x => x.Name !== f.Key)]));
  } else if (s.enum) { f.Kind = 'Option'; f.Options = s.enum.filter(v => v !== null); }
  else if (type === 'boolean') f.Kind = 'Switch';
  else if (type === 'integer') f.Kind = 'Whole';
  else if (type === 'number' || s.hytale?.type === 'Number' || real(s)) f.Kind = 'Decimal';
  else if (type === 'string') f.Kind = 'Text';
  else if (type === 'object' && s.properties && depth < 3) { f.Kind = 'Group'; f.Fields = fields(s, file, depth + 1); }
  if (f.Kind === 'Group') delete f.Default;
  return f;
}

function fields(raw, from, depth) {
  const [s, file] = resolve(raw, from);
  return Object.entries(s.properties ?? {}).filter(([name]) => !name.startsWith('$')).map(([name, p]) => field(name, p, file, depth));
}

const result = { Server: fields(read('HytaleServerConfig.json'), 'HytaleServerConfig.json', 0), World: fields(read('WorldConfig.json'), 'WorldConfig.json', 0) };
fs.writeFileSync(target, JSON.stringify(result, null, 1) + '\n');
