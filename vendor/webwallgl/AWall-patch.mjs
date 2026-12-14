// WebWallGL 3.0.2 local compatibility fix: pass the render texture map to
// captureEmptyComposeAtZOrder instead of referring to an unbound `textures`.
// Run once against the unmodified pinned UMD bundle. Fails on unexpected input.
import fs from 'node:fs';
import path from 'node:path';
import {fileURLToPath} from 'node:url';
const root=path.dirname(fileURLToPath(import.meta.url));
let file=path.join(root,'webwallgl.global.min.js'),s=fs.readFileSync(file,'utf8');
function exact(old,value,count){const n=s.split(old).length-1;if(n!==count)throw Error(`Unexpected patch count ${n} for ${old}`);s=s.split(old).join(value);}
exact('async function Nu(E,U,K,Z,ie,ve){','async function Nu(E,U,K,Z,ie,ve,awTextures){',1);
exact('eo(E,textures,U,K,Z,ie,ve)','eo(E,awTextures,U,K,Z,ie,ve)',1);
exact('Nu(le,J,Pe,K,Z,ie)','Nu(le,J,Pe,K,Z,ie,U)',2);
fs.writeFileSync(file,s);
