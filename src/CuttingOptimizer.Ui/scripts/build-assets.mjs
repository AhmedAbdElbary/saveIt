import { copyFileSync, mkdirSync, readFileSync, writeFileSync } from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import * as sass from 'sass';

const scriptDir = path.dirname(fileURLToPath(import.meta.url));
const projectRoot = path.resolve(scriptDir, '..');
const scssEntry = path.join(projectRoot, 'styles', 'carbon.scss');
const cssOutPath = path.join(projectRoot, 'wwwroot', 'css', 'carbon.css');
const fontsOutDir = path.join(projectRoot, 'wwwroot', 'fonts');
const licensesOutDir = path.join(projectRoot, 'wwwroot', 'licenses');
const nodeModulesDir = path.join(projectRoot, 'node_modules');
const cssOnly = process.argv.includes('--css-only');

const fontCopies = [
  {
    source: path.join(nodeModulesDir, '@ibm', 'plex-sans', 'fonts', 'complete', 'woff2', 'IBMPlexSans-Regular.woff2'),
    destination: path.join(fontsOutDir, 'IBMPlexSans-Regular.woff2'),
  },
  {
    source: path.join(nodeModulesDir, '@ibm', 'plex-sans', 'fonts', 'complete', 'woff2', 'IBMPlexSans-SemiBold.woff2'),
    destination: path.join(fontsOutDir, 'IBMPlexSans-SemiBold.woff2'),
  },
  {
    source: path.join(nodeModulesDir, '@ibm', 'plex-mono', 'fonts', 'complete', 'woff2', 'IBMPlexMono-Regular.woff2'),
    destination: path.join(fontsOutDir, 'IBMPlexMono-Regular.woff2'),
  },
];

function buildCss() {
  const result = sass.compile(scssEntry, {
    loadPaths: [nodeModulesDir],
    style: 'expanded',
    sourceMap: false,
    quietDeps: true,
    silenceDeprecations: ['import'],
  });

  const normalizedCss = result.css.replace(/\r\n/g, '\n').trimEnd() + '\n';
  mkdirSync(path.dirname(cssOutPath), { recursive: true });
  writeFileSync(cssOutPath, normalizedCss, 'utf8');
  console.log(`Built ${path.relative(projectRoot, cssOutPath)} (${Buffer.byteLength(normalizedCss, 'utf8')} bytes).`);
}

function copyFontsAndLicense() {
  mkdirSync(fontsOutDir, { recursive: true });
  for (const font of fontCopies) {
    copyFileSync(font.source, font.destination);
    console.log(`Copied ${path.relative(projectRoot, font.destination)}.`);
  }

  const licenseSource = path.join(nodeModulesDir, '@ibm', 'plex-sans', 'LICENSE.txt');
  const licenseDestination = path.join(fontsOutDir, 'OFL-1.1.txt');
  const licenseText = readFileSync(licenseSource, 'utf8').replace(/\r\n/g, '\n');
  writeFileSync(licenseDestination, licenseText, 'utf8');
  console.log(`Copied ${path.relative(projectRoot, licenseDestination)}.`);
}

function copyCarbonLicense() {
  const stylesLicenseSource = path.join(nodeModulesDir, '@carbon', 'styles', 'LICENSE');
  const iconsLicenseSource = path.join(nodeModulesDir, '@carbon', 'icons', 'LICENSE');
  const stylesLicenseText = readFileSync(stylesLicenseSource, 'utf8').replace(/\r\n/g, '\n');
  const iconsLicenseText = readFileSync(iconsLicenseSource, 'utf8').replace(/\r\n/g, '\n');

  if (stylesLicenseText !== iconsLicenseText) {
    throw new Error('@carbon/styles and @carbon/icons LICENSE texts differ; bundle each license separately.');
  }

  mkdirSync(licensesOutDir, { recursive: true });
  const licenseDestination = path.join(licensesOutDir, 'Apache-2.0.txt');
  writeFileSync(licenseDestination, stylesLicenseText, 'utf8');
  console.log(`Copied ${path.relative(projectRoot, licenseDestination)}.`);
}

buildCss();
if (!cssOnly) {
  copyFontsAndLicense();
  copyCarbonLicense();
}
