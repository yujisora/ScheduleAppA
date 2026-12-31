import * as pdfjsLib from 'https://cdn.jsdelivr.net/npm/pdfjs-dist@4.10.38/build/pdf.min.mjs';
import TesseractEsm from 'https://cdn.jsdelivr.net/npm/tesseract.js@5/dist/tesseract.esm.min.js';

const createWorker = TesseractEsm?.createWorker ?? TesseractEsm?.default?.createWorker;

pdfjsLib.GlobalWorkerOptions.workerSrc =
    'https://cdn.jsdelivr.net/npm/pdfjs-dist@4.10.38/build/pdf.worker.min.mjs';

const SUBJECT_CODE_PATTERN = '(?:INGL\\d+|ING\\d+|PRIN\\d+|IOT|AWEB|INTE|[A-Z]{5})';
const SUBJECT_CODE_RE = new RegExp(`^${SUBJECT_CODE_PATTERN}$`);
const SUBJECT_CODE_TOKEN_RE = new RegExp(`\\b${SUBJECT_CODE_PATTERN}\\b`, 'g');
const IGNORED_SUBJECT_CODES = new Set();

// Robust program prefix normalization for legacy and OCR-misread cases.
// These are used to normalize program prefixes to a canonical form for group IDs.
// More can be added as needed to handle legacy or OCR-misread cases.
const PROGRAM_PREFIX_MAP = [
    { re: /^TECNOLOGIAS?\s*(?:DE\s*)?(?:LA\s*)?INFORMACION(?:\s+E?\s*INNOVACION\s+DIGITAL)?$/i, code: 'TI' },
    { re: /^TI$/i, code: 'TI' },
    { re: /^IDGS$/i, code: 'IDGS' }, // Remove after 04/2027 [patch].
    { re: /^IGDS$/i, code: 'IGDS' }, // Remove after 04/2027 [patch].
    { re: /^IEVND$/i, code: 'IEVND' }, // Remove after 04/2027 [patch].
    { re: /^DESARROLLO(?:\s+Y)?\s*GESTION(?:\s+DE)?\s*SOFTWARE$/i, code: 'DGS' }, // Remove after 04/2027 [patch].
    { re: /^ENTORNOS?\s*VIRTUALES(?:\s+Y)?\s*NEGOCIOS?(?:\s+DIGITALES)?$/i, code: 'EVN' }, // Remove after 04/2027 [patch].
];

// Cache for known subjects catalog to avoid repeated fetches.
let knownCatalogCache = null;

function createEmptyCatalog() {
    return {
        all: new Map(),
        byTerm: {
            term1: new Map(),
            term2: new Map(),
            term3: new Map(),
            term4: new Map(),
            term5: new Map(),
            // Term 6 intentionally omitted [Estadías TSU].
            term7: new Map(),
            term8: new Map(),
            term9: new Map(),
            term10: new Map(),
            // Term 11 intentionally omitted [Estadías Ingeniería].
        },
    };
}

// Normalize program prefix from raw text to a canonical form for group IDs.
// This handles legacy program names, OCR misreads, and common variations.
function normalizeProgramPrefix(rawPrefix) {
    const cleaned = cleanText(stripAccents(rawPrefix || '')).toUpperCase();
    if (!cleaned) return '';

    for (const entry of PROGRAM_PREFIX_MAP) {
        if (entry.re.test(cleaned)) return entry.code;
    }

    const compact = cleaned.replace(/[^A-Z0-9]/g, '');
    if (/^[A-Z]{2,8}$/.test(compact)) return compact;

    // Fallback: generate initials from words, ignoring common stop words.
    const initials = cleaned
        .split(/\s+/)
        .filter(w => w && !/^(DE|DEL|LA|LAS|LOS|Y|E|EN|PARA)$/i.test(w))
        .map(w => w[0])
        .join('');
    return initials || compact;
}

function normalizeGroupId(rawGroup) {
    let cleaned = cleanText(stripAccents(rawGroup || '')).toUpperCase();
    if (!cleaned) return '';

    // Reject obvious OCR subject-header false positives.
    if (/^INGLES?1?V+$/.test(cleaned)) return '';

    // Legacy OCR/typo fix for TI12A..TI18Z.
    cleaned = cleaned.replace(/^T1([24578][A-Z])$/, 'TI$1');

    // OCR TI7A -> TIZ7A.
    cleaned = cleaned.replace(/^TIZ(\d{1,2}[A-Z])$/, 'TI$1');

    // OCR TI1A..TI1F misread as TMA, TME, TB, TIC, TD, TF.
    if (cleaned === 'TMA') cleaned = 'TI1A';
    cleaned = cleaned.replace(/^TM([A-Z])$/, 'TI1$1');
    cleaned = cleaned.replace(/^TI?([B-F])$/, 'TI1$1');

    // OCR TI2A..TI2F misread as TMA, TME, TB, TIC, TD, TF.
    const match = cleaned.match(/^(.+?)\s*(\d{1,2})\s*([A-Z])$/);
    if (match) {
        const prefix = normalizeProgramPrefix(match[1]);
        if (prefix) return `${prefix}${match[2]}${match[3]}`;
    }

    // Compact form: TI12A, DGS3B, EVN5C, etc.
    const compactMatch = cleaned.match(/^([A-Z]{2,8})(\d{1,2})([A-Z])$/);
    if (compactMatch) {
        const prefix = normalizeProgramPrefix(compactMatch[1]);
        return `${prefix}${compactMatch[2]}${compactMatch[3]}`;
    }

    return cleaned.replace(/[^A-Z0-9]/g, '');
}

// Extract the group ID from the full lines of text or from the raw items if necessary.
function extractGroupId(fullLines, items) {
    const stopWords =
        '(?=\\s+(?:Asignatura(?:\\s*-\\s*Profesor(?:\\s*-\\s*Aula)?)?|Profesor(?:\\s+Aula)?|Aula|Tutor:|Profesores:|Asignaturas:|Lunes|Martes|Mierc(?:oles)?|Jueves|Viernes|$))';
    // Words to stop at when matching inline group IDs.

    for (let i = 0; i < fullLines.length; i++) {
        const rawText = fullLines[i].text;
        const normText = cleanText(stripAccents(rawText));

        const inlineMatch = normText.match(
            new RegExp(`Grupo\\s*:?\\s*(.+?)${stopWords}`, 'i')
        );
        if (inlineMatch) {
            const candidate = normalizeGroupId(inlineMatch[1]);
            if (candidate) return candidate;
        }

        if (/^Grupo\s*:?\s*$/i.test(normText) && i + 1 < fullLines.length) {
            const candidate = normalizeGroupId(fullLines[i + 1].text);
            if (candidate) return candidate;
        }
    }

    const joined = cleanText(stripAccents(items.map(i => i.str).join(' ')));

    // Attempt to match long program names with grade and section (e.g., "TECNOLOGIAS DE LA INFORMACION 10A").
    const longProgramMatch = joined.match(
        /\b((?:TECNOLOGIAS?\s*(?:DE\s*)?(?:LA\s*)?INFORMACION(?:\s+E?\s*INNOVACION\s+DIGITAL)?|DESARROLLO(?:\s+Y)?\s*GESTION(?:\s+DE)?\s*SOFTWARE|ENTORNOS?\s*VIRTUALES(?:\s+Y)?\s*NEGOCIOS?(?:\s+DIGITALES)?)\s+\d{1,2}\s*[A-Z])\b/i
    );
    if (longProgramMatch) {
        const candidate = normalizeGroupId(longProgramMatch[1]);
        if (candidate) return candidate;
    }

    // Remove IDGS, IGDS, and IEVND after 04/2027 [patch].
    const codeMatch = joined.match(
        /\b((?:T1[24578]|TIZ\d{1,2}|TI|IDGS|IGDS|IEVND|TMA|TM[A-Z]|[A-Z]{3,6})\s*\d{1,2}\s*[A-Z]|TMA)\b/i
    );
    return codeMatch ? normalizeGroupId(codeMatch[1]) : '';
}

// Determine the term key (term1, term2, ..., term10) for a given group ID.
function getTermKeyForGroup(groupId) {
    const cleaned = normalizeGroupId(groupId);
    const m = cleaned.match(/^[A-Z]{2,8}(\d{1,2})[A-Z]$/);
    if (!m) return null;
    const grade = parseInt(m[1], 10);
    if (grade === 6 || grade === 11) return null;
    if (grade >= 1 && grade <= 10) return `term${grade}`;
    return null;
}

// Lookup a subject entry in the catalog by code and group ID, considering term-specific entries first.
function lookupSubjectEntry(catalog, code, groupId) {
    if (!catalog || !code) return null;
    const termKey = getTermKeyForGroup(groupId);
    if (termKey && catalog.byTerm[termKey]?.has(code)) {
        return catalog.byTerm[termKey].get(code);
    }
    return catalog.all.get(code) || null;
}

// Load the known subjects catalog from a JSON file, caching the result for future calls.
export async function loadKnownSubjects(url = '/Content/parser/known-subjects.json') {
    if (knownCatalogCache) return knownCatalogCache;

    const catalog = createEmptyCatalog();

    try {
        const res = await fetch(url, { cache: 'no-store' });
        if (!res.ok) {
            knownCatalogCache = catalog;
            return knownCatalogCache;
        }

        const data = await res.json();
        const terms = data?.terms || {};

        for (const [termKey, entries] of Object.entries(terms)) {
            if (!entries || typeof entries !== 'object') continue;
            if (!catalog.byTerm[termKey]) {
                catalog.byTerm[termKey] = new Map();
            }

            for (const [rawCode, value] of Object.entries(entries)) {
                const code = normalizeSubjectCode(rawCode);
                if (!code) continue;

                const pdfName = cleanText(
                    typeof value === 'string' ? value : (value?.pdfName || value?.fullName || code)
                );
                const fullName = cleanText(
                    typeof value === 'string' ? value : (value?.fullName || value?.pdfName || code)
                );

                const entry = { pdfName, fullName };
                catalog.byTerm[termKey].set(code, entry);
                catalog.all.set(code, entry);
            }
        }
    } catch {
        // Return an empty catalog when known-subjects.json cannot be loaded.
    }

    knownCatalogCache = catalog;
    return knownCatalogCache;
}

function cleanText(text) {
    return (text || '').replace(/\s+/g, ' ').trim();
}

function stripAccents(text) {
    return (text || '').normalize('NFD').replace(/[\u0300-\u036f]/g, '');
}

// Determine if a line of text is considered "noise" and should be ignored when parsing.
// In this case, the function checks for the headers, dates, or lines with only non-word characters.
function isNoiseLine(line) {
    return /^(Grupo:|Tutor:|Profesores:|Asignaturas:|Lunes|Martes|Mi[eé]rcoles|Jueves|Viernes)\b/i.test(line)
        || /^\d{1,2}\/\d{1,2}\/\d{4}/.test(line)
        || /^[\W_]+$/.test(line);
}

// Check if a subject title is meaningful by ensuring it has at least 3 letters and is not considered noise.
function hasMeaningfulSubjectTitle(name) {
    const cleaned = cleanText(name);
    if (!cleaned || isNoiseLine(cleaned)) return false;
    const letters = (stripAccents(cleaned).match(/[A-Za-z]/g) || []).length;
    return letters >= 3;
}

// Check if a cell's text indicates that it contains only a room number or is empty, which means it lacks subject or teacher information.
function isRoomOnlyCell(cellText) {
    return /^(?:AUL(?:A)?\s*\d{1,3}|NONE)$/i.test(cleanText(cellText));
}

// Extract the room number from raw text, handling various formats and cleaning the input.
function extractRoomNumber(raw) {
    const cleaned = cleanText(raw).toUpperCase();
    if (!cleaned || cleaned === 'NONE') return null;
    const match = cleaned.match(/\b(?:AUL(?:A)?\s*|A)?(\d{1,3})\b/);
    if (match) return match[1];
    const digits = cleaned.replace(/\D+/g, '');
    return digits || null;
}

// Determine if a given time slot corresponds to the scheduled recess period (10:00 AM to 10:30 AM).
function isRecessSlot(startTime, endTime) {
    return startTime === '10:00:00' && endTime === '10:30:00';
}

// Normalize a raw time string (e.g., "9:30") to a standardized format ("09:30:00").
// This is done to ensure consistent time representation for parsing and comparison.
function normalizeTime(raw) {
    const m = (raw || '').trim().match(/^(\d{1,2}):(\d{2})$/);
    if (!m) return null;
    const h = m[1].padStart(2, '0');
    return `${h}:${m[2]}:00`;
}

function normalizeSubjectCode(raw) {
    const code = stripAccents(cleanText(raw)).toUpperCase().replace(/[^A-Z0-9]/g, '');
    if (!SUBJECT_CODE_RE.test(code)) return null;
    if (IGNORED_SUBJECT_CODES.has(code)) return null;
    return code;
}

function addNullReason(list, entry) {
    list.push({
        scope: entry.scope,
        page: entry.page ?? null,
        groupId: entry.groupId ?? null,
        dayOfWeek: entry.dayOfWeek ?? null,
        startTime: entry.startTime ?? null,
        field: entry.field,
        reason: entry.reason,
        detail: entry.detail ?? null
    });
}

function groupItemsByRow(items, tolerance = 4) {
    const rows = [];
    for (const item of items) {
        const y = item.transform[5];
        let row = rows.find(r => Math.abs(r.y - y) <= tolerance);
        if (!row) {
            row = { y, items: [] };
            rows.push(row);
        }
        row.items.push(item);
    }
    rows.sort((a, b) => b.y - a.y);
    for (const r of rows) {
        r.items.sort((a, b) => a.transform[4] - b.transform[4]);
    }
    return rows;
}

// Split the raw text of the teacher legend into individual entries of {id, name}.
function splitTeacherLegendEntries(rawText) {
    const text = cleanText(rawText)
        .replace(/^Profesores:\s*/i, '')
        .replace(/Asignaturas:.*$/i, '')
        .trim();

    if (!text) return [];

    const entries = [];
    const pattern = /(\d{1,3})\s*([A-ZÁÉÍÓÚÜÑa-záéíóúüñ .'-]+?)(?=(?:\s*\d{1,3}\s*[A-ZÁÉÍÓÚÜÑa-záéíóúüñ])|$)/g;

    let match;
    while ((match = pattern.exec(text)) !== null) {
        const id = parseInt(match[1], 10);
        const name = cleanText(match[2]);
        if (id > 0 && id <= 999 && name) {
            entries.push({ id, name });
        }
    }

    return entries;
}

function splitSubjectLegendLine(line) {
    const normalizedForMatch = stripAccents(line).toUpperCase();
    const matches = [...normalizedForMatch.matchAll(SUBJECT_CODE_TOKEN_RE)];
    if (matches.length === 0) return [];

    const results = [];
    for (let i = 0; i < matches.length; i++) {
        const start = matches[i].index;
        const code = normalizeSubjectCode(matches[i][0]);
        const nextStart = i + 1 < matches.length ? matches[i + 1].index : line.length;
        const rawSlice = line.slice(start + matches[i][0].length, nextStart);
        const name = cleanText(rawSlice.replace(/^[\s:\-–—]+/, ''));
        if (code) {
            results.push({ code, name: hasMeaningfulSubjectTitle(name) ? name : code });
        }
    }
    return results;
}

function getSubjectColumnBands(items, legendTopY, legendBottomY) {
    const headers = items
        .filter(i => /^Asignaturas:/i.test(cleanText(i.str)))
        .map(i => ({ x: i.transform[4], y: i.transform[5] }))
        .sort((a, b) => a.x - b.x);

    if (headers.length >= 2) {
        const bands = [];
        for (let i = 0; i < headers.length; i++) {
            const left = i === 0 ? -Infinity : (headers[i - 1].x + headers[i].x) / 2;
            const right = i + 1 < headers.length ? (headers[i].x + headers[i + 1].x) / 2 : Infinity;
            bands.push({ left, right, topY: headers[i].y + 4, bottomY: legendBottomY });
        }
        return bands;
    }

    const fallbackX = headers.length === 1 ? headers[0].x : 300;
    return [
        { left: -Infinity, right: fallbackX, topY: legendTopY + 4, bottomY: legendBottomY },
        { left: fallbackX, right: Infinity, topY: legendTopY + 4, bottomY: legendBottomY }
    ];
}

async function renderPageToCanvas(page, scale = 3.0) {
    const viewport = page.getViewport({ scale });
    const canvas = document.createElement('canvas');
    canvas.width = viewport.width;
    canvas.height = viewport.height;
    const ctx = canvas.getContext('2d');
    await page.render({ canvasContext: ctx, viewport }).promise;
    return canvas;
}

async function renderHeaderCropToCanvas(page, scale = 4.0, heightRatio = 0.28) {
    const viewport = page.getViewport({ scale });
    const cropHeight = Math.ceil(viewport.height * heightRatio);

    const fullCanvas = document.createElement('canvas');
    fullCanvas.width = viewport.width;
    fullCanvas.height = viewport.height;
    const fullCtx = fullCanvas.getContext('2d');
    await page.render({ canvasContext: fullCtx, viewport }).promise;

    const cropCanvas = document.createElement('canvas');
    cropCanvas.width = viewport.width;
    cropCanvas.height = cropHeight;
    const cropCtx = cropCanvas.getContext('2d');
    cropCtx.drawImage(
        fullCanvas,
        0, 0, viewport.width, cropHeight,
        0, 0, viewport.width, cropHeight
    );
    return cropCanvas;
}

async function retryHeaderOcrForGroupId(page, pageNum, worker) {
    const scales = [4.0, 5.0];

    for (const scale of scales) {
        const cropCanvas = await renderHeaderCropToCanvas(page, scale, 0.28);
        const { data } = await worker.recognize(cropCanvas);
        const words = data?.words || [];
        const headerItems = words
            .map(w => ({
                str: cleanText(w.text),
                transform: [1, 0, 0, 1, w.bbox?.x0 ?? 0, -(w.bbox?.y0 ?? 0)]
            }))
            .filter(i => i.str);

        const rows = groupItemsByRow(headerItems);
        const lines = rows.map(r => ({ y: r.y, text: cleanText(r.items.map(i => i.str).join(' ')) }));
        const groupId = extractGroupId(lines, headerItems);

        if (groupId) {
            console.log(`[OCR HEADER RETRY] Page ${pageNum}: recovered ${groupId} at scale=${scale}`);
            return { groupId, headerItems };
        }
    }

    return null;
}

async function getOcrItemsForPage(page, pageNum, worker, nullReasons) {
    const msg = `Page ${pageNum}: no embedded PDF text found; using OCR fallback.`;
    console.error(`[OCR FALLBACK] ${msg}`);
    addNullReason(nullReasons, {
        scope: 'page',
        page: pageNum,
        field: 'textContent',
        reason: 'ocr_fallback_used',
        detail: msg
    });

    const canvas = await renderPageToCanvas(page, 3.0);
    const { data } = await worker.recognize(canvas);

    const words = data?.words || [];
    if (words.length > 0) {
        return words
            .map(w => ({
                str: cleanText(w.text),
                transform: [1, 0, 0, 1, w.bbox?.x0 ?? 0, -(w.bbox?.y0 ?? 0)]
            }))
            .filter(i => i.str);
    }

    const lines = data?.lines || [];
    return lines
        .map(l => ({
            str: cleanText(l.text),
            transform: [1, 0, 0, 1, l.bbox?.x0 ?? 0, -(l.bbox?.y0 ?? 0)]
        }))
        .filter(i => i.str);
}

function parsePage(items, warnings, nullReasons, pageNum, catalog, usedOcr = false, suppressMissingGroupWarning = false) {
    const rows = groupItemsByRow(items);
    const fullLines = rows.map(r => ({
        y: r.y,
        text: cleanText(r.items.map(i => i.str).join(' '))
    }));

    const periodLine = fullLines.find(l => /SEPTIEMBRE|ENERO|MAYO|ABRIL/i.test(l.text));
    const period = periodLine ? periodLine.text : 'ENERO - ABRIL 2027';

    const groupId = extractGroupId(fullLines, items);
    if (!groupId) {
        console.log(`[page ${pageNum} debug] NO_ID (usedOcr=${usedOcr}) lines:`, fullLines.slice(0, 8).map(l => l.text));
        if (!suppressMissingGroupWarning) {
            warnings.push(`Page ${pageNum}: missing Group ID.`);
            addNullReason(nullReasons, {
                scope: 'group',
                page: pageNum,
                field: 'id',
                reason: 'missing_group_id',
                detail: 'Could not read Grupo header on page.'
            });
        }
        return null;
    }

    let tutorName = null;
    for (const l of fullLines) {
        const m = l.text.match(/Tutor:\s*(.+)$/i);
        if (m) {
            const cleaned = cleanText(m[1]);
            if (cleaned) tutorName = cleaned;
            break;
        }
    }
    if (!tutorName) {
        addNullReason(nullReasons, {
            scope: 'group',
            page: pageNum,
            groupId,
            field: 'tutorName',
            reason: 'tutor_not_defined',
            detail: 'Tutor field missing or blank on page.'
        });
    }

    const rawAnchors = [];
    for (const item of items) {
        const s = cleanText(item.str).toLowerCase();
        const x = item.transform[4];
        const y = item.transform[5];
        if (s.startsWith('lunes')) rawAnchors.push({ day: 1, x, y });
        else if (s.startsWith('martes')) rawAnchors.push({ day: 2, x, y });
        else if (s.startsWith('miérc') || s.startsWith('mierc') || s.startsWith('mié')) {
            rawAnchors.push({ day: 3, x, y });
        } else if (s.startsWith('jueves')) rawAnchors.push({ day: 4, x, y });
        else if (s.startsWith('viernes')) rawAnchors.push({ day: 5, x, y });
    }

    const anchorByDay = new Map();
    for (const a of rawAnchors) {
        if (!anchorByDay.has(a.day)) anchorByDay.set(a.day, a);
    }
    const dayAnchors = Array.from(anchorByDay.values()).sort((a, b) => a.x - b.x);

    const timeItems = items
        .map(i => ({ text: i.str.trim(), x: i.transform[4], y: i.transform[5] }))
        .filter(i => /^\d{1,2}:\d{2}$/.test(i.text));

    const timeClusters = [];
    for (const t of timeItems) {
        let cluster = timeClusters.find(c => Math.abs(c.y - t.y) <= 6);
        if (!cluster) {
            cluster = { y: t.y, items: [] };
            timeClusters.push(cluster);
        }
        cluster.items.push(t);
    }
    timeClusters.sort((a, b) => b.y - a.y);

    const timeSlots = timeClusters
        .map(c => ({
            y: c.y,
            label: c.items.sort((a, b) => a.x - b.x)[0].text
        }))
        .filter((slot, idx, arr) => idx === 0 || slot.label !== arr[idx - 1].label);

    const teachers = [];
    const subjects = [];

    const profHeader = items.find(i => /^Profesores:/i.test(cleanText(i.str)));
    const asigHeader = items.find(i => /^Asignaturas:/i.test(cleanText(i.str)));
    const footerLine = fullLines.find(l => /\d{1,2}\/\d{1,2}\/\d{4}/.test(l.text));

    const legendTopY = Math.max(
        profHeader ? profHeader.transform[5] : -Infinity,
        asigHeader ? asigHeader.transform[5] : -Infinity
    );
    const legendBottomY = footerLine ? footerLine.y : -9999;

    if (Number.isFinite(legendTopY)) {
        const legendItems = items.filter(i => {
            const y = i.transform[5];
            const t = cleanText(i.str);
            return t && y <= legendTopY + 4 && y > legendBottomY + 2;
        });

        const legendText = legendItems
            .slice()
            .sort((a, b) => b.transform[5] - a.transform[5] || a.transform[4] - b.transform[4])
            .map(i => i.str)
            .join(' ');

        for (const entry of splitTeacherLegendEntries(legendText)) {
            const prev = teachers.find(t => t.id === entry.id);
            if (!prev) {
                teachers.push(entry);
            } else if (entry.name.length > prev.name.length) {
                prev.name = entry.name;
            }
        }

        const bands = getSubjectColumnBands(items, legendTopY, legendBottomY);
        for (const band of bands) {
            const bandItems = legendItems.filter(i => {
                const x = i.transform[4];
                const y = i.transform[5];
                return x >= band.left && x < band.right && y <= band.topY && y > band.bottomY;
            });

            const bucketRows = groupItemsByRow(bandItems, 4);
            let inSubjects = false;
            let currentSubject = null;

            for (const r of bucketRows) {
                const line = cleanText(r.items.map(i => i.str).join(' '));
                if (!line || isNoiseLine(line)) continue;

                if (/^Profesores:/i.test(line)) {
                    inSubjects = false;
                    currentSubject = null;
                    continue;
                }
                if (/^Asignaturas:/i.test(line)) {
                    inSubjects = true;
                    currentSubject = null;
                    continue;
                }
                if (!inSubjects) continue;

                const entries = splitSubjectLegendLine(line);
                if (entries.length > 0) {
                    for (const entry of entries) {
                        const catalogEntry = lookupSubjectEntry(catalog, entry.code, groupId);
                        if (!catalogEntry) {
                            subjects.push(entry);
                        }
                    }
                    currentSubject = entries[entries.length - 1];
                } else if (currentSubject && !lookupSubjectEntry(catalog, currentSubject.code, groupId) && line.length <= 60) {
                    currentSubject.name = cleanText(`${currentSubject.name} ${line}`);
                }
            }
        }
    }

    const sessions = [];
    const legendCodes = new Set(subjects.map(s => s.code));

    if (dayAnchors.length >= 5 && timeSlots.length >= 2) {
        for (let d = 0; d < dayAnchors.length; d++) {
            const day = dayAnchors[d].day;
            const xMin = dayAnchors[d].x - 30;
            const xMax = d + 1 < dayAnchors.length
                ? (dayAnchors[d].x + dayAnchors[d + 1].x) / 2
                : dayAnchors[d].x + 120;

            for (let s = 0; s < timeSlots.length - 1; s++) {
                const startTime = normalizeTime(timeSlots[s].label);
                const endTime = normalizeTime(timeSlots[s + 1].label);
                if (!startTime || !endTime || endTime <= startTime) continue;

                const yTop = timeSlots[s].y + 4;
                const yBot = timeSlots[s + 1].y + 4;

                const cellText = cleanText(
                    items
                        .filter(i => {
                            const x = i.transform[4];
                            const y = i.transform[5];
                            return x >= xMin && x < xMax && y < yTop && y >= yBot;
                        })
                        .map(i => i.str)
                        .join(' ')
                );

                const roomMatch = cellText.match(/\b(AUL(?:A)?\s*\d{1,3}|A\d{2})\b/i);
                const room = roomMatch ? extractRoomNumber(roomMatch[1]) : null;

                if (isRecessSlot(startTime, endTime)) {
                    sessions.push({
                        groupId,
                        dayOfWeek: day,
                        startTime,
                        endTime,
                        subjectCode: '',
                        teacherId: null,
                        room,
                        status: 'RECESS',
                        rawCellText: cellText || 'RECESO (10:00-10:30)'
                    });
                    addNullReason(nullReasons, {
                        scope: 'session',
                        page: pageNum,
                        groupId,
                        dayOfWeek: day,
                        startTime,
                        field: 'subjectCode,teacherId',
                        reason: 'recess_window',
                        detail: cellText || 'Scheduled 10:00:00-10:30:00 recess.'
                    });
                    continue;
                }

                if (!cellText || isRoomOnlyCell(cellText)) {
                    sessions.push({
                        groupId,
                        dayOfWeek: day,
                        startTime,
                        endTime,
                        subjectCode: '',
                        teacherId: null,
                        room,
                        status: 'EMPTY',
                        rawCellText: null
                    });
                    addNullReason(nullReasons, {
                        scope: 'session',
                        page: pageNum,
                        groupId,
                        dayOfWeek: day,
                        startTime,
                        field: 'subjectCode,teacherId',
                        reason: !cellText ? 'empty_timeslot' : 'room_only_cell',
                        detail: cellText || null
                    });
                    continue;
                }

                const teacherMatch = cellText.match(/\((\d{1,3})\)/);
                const teacherId = teacherMatch ? parseInt(teacherMatch[1], 10) : null;

                const rawTokens = (stripAccents(cellText).toUpperCase().match(SUBJECT_CODE_TOKEN_RE) || [])
                    .map(t => cleanText(t).toUpperCase().replace(/[^A-Z0-9]/g, ''));

                const validTokens = rawTokens
                    .map(normalizeSubjectCode)
                    .filter(Boolean);

                const catalogMatch = validTokens.find(tok => Boolean(lookupSubjectEntry(catalog, tok, groupId)));
                const legendMatch = catalogMatch || validTokens.find(tok => legendCodes.has(tok));

                const subjectCode = legendMatch || validTokens[0] || null;
                const isKnownSubject = Boolean(legendMatch);

                if (!subjectCode) {
                    addNullReason(nullReasons, {
                        scope: 'session',
                        page: pageNum,
                        groupId,
                        dayOfWeek: day,
                        startTime,
                        field: 'subjectCode',
                        reason: 'subject_parse_error',
                        detail: cellText
                    });
                } else if (!isKnownSubject) {
                    addNullReason(nullReasons, {
                        scope: 'session',
                        page: pageNum,
                        groupId,
                        dayOfWeek: day,
                        startTime,
                        field: 'subjectCode',
                        reason: 'subject_not_in_catalog',
                        detail: `${subjectCode} (${cellText})`
                    });
                }

                if (teacherId === null) {
                    addNullReason(nullReasons, {
                        scope: 'session',
                        page: pageNum,
                        groupId,
                        dayOfWeek: day,
                        startTime,
                        field: 'teacherId',
                        reason: 'teacher_parse_error',
                        detail: cellText
                    });
                }

                const status = (isKnownSubject && teacherId !== null)
                    ? 'ASSIGNED'
                    : 'NEEDS_REVIEW';

                sessions.push({
                    groupId,
                    dayOfWeek: day,
                    startTime,
                    endTime,
                    subjectCode,
                    teacherId,
                    room,
                    status,
                    rawCellText: cellText
                });
            }
        }
    } else {
        warnings.push(
            `Page ${pageNum} (${groupId}): grid mismatch (days=${dayAnchors.length}, times=${timeSlots.length}).`
        );
        addNullReason(nullReasons, {
            scope: 'page',
            page: pageNum,
            groupId,
            field: 'sessions',
            reason: 'grid_mismatch',
            detail: `days=${dayAnchors.length}, times=${timeSlots.length}`
        });
    }

    const pageRoomFallback = sessions.map(s => s.room).find(r => Boolean(r)) || null;
    for (const s of sessions) {
        if (!s.room) {
            if (pageRoomFallback) {
                s.room = pageRoomFallback;
            } else {
                addNullReason(nullReasons, {
                    scope: 'session',
                    page: pageNum,
                    groupId,
                    dayOfWeek: s.dayOfWeek,
                    startTime: s.startTime,
                    field: 'room',
                    reason: 'room_not_found',
                    detail: s.rawCellText || null
                });
            }
        }
    }

    return {
        period,
        group: { id: groupId, tutorName },
        teachers,
        subjects,
        sessions
    };
}

export async function parseSchedulePdf(file, onProgress) {
    const catalog = await loadKnownSubjects();
    const buffer = await file.arrayBuffer();
    const pdf = await pdfjsLib.getDocument({ data: buffer }).promise;

    const warnings = [];
    const nullReasons = [];
    const groupsMap = new Map();
    const teachersMap = new Map();
    const subjectsMap = new Map();
    const sessions = [];
    let periodName = 'ENERO - ABRIL 2027';
    let ocrWorker = null;

    try {
        for (let p = 1; p <= pdf.numPages; p++) {
            const page = await pdf.getPage(p);
            const content = await page.getTextContent();
            let items = content.items || [];
            let usedOcr = false;

            if (items.length === 0) {
                usedOcr = true;
                if (onProgress) onProgress(p, pdf.numPages, { usedOcr: true });
                if (!ocrWorker) {
                    if (typeof createWorker !== 'function') {
                        throw new Error('Tesseract createWorker could not be resolved from ESM bundle.');
                    }
                    ocrWorker = await createWorker('spa', 1, {
                        logger: () => { }
                    });
                    await ocrWorker.setParameters({
                        preserve_interword_spaces: '1'
                    });
                }
                items = await getOcrItemsForPage(page, p, ocrWorker, nullReasons);
            } else if (onProgress) {
                onProgress(p, pdf.numPages, { usedOcr: false });
            }

            let parsed = parsePage(items, warnings, nullReasons, p, catalog, usedOcr, usedOcr && Boolean(ocrWorker));

            if (!parsed && usedOcr && ocrWorker) {
                const recovered = await retryHeaderOcrForGroupId(page, p, ocrWorker);
                if (recovered) {
                    const syntheticHeader = [
                        { str: `Grupo: ${recovered.groupId}`, transform: [1, 0, 0, 1, 40, 9999] },
                        ...items
                    ];
                    parsed = parsePage(syntheticHeader, warnings, nullReasons, p, catalog, usedOcr, false);
                } else {
                    warnings.push(`Page ${p}: missing Group ID.`);
                    addNullReason(nullReasons, {
                        scope: 'group',
                        page: p,
                        field: 'id',
                        reason: 'missing_group_id',
                        detail: 'Could not read Grupo header on page after OCR header retry.'
                    });
                }
            }

            console.log(
                parsed
                    ? `[page ${p}] OK (${usedOcr ? 'OCR' : 'TEXT'}) group=${parsed.group.id} sessions=${parsed.sessions.length}`
                    : `[page ${p}] FAIL (${usedOcr ? 'OCR' : 'TEXT'}) missing groupId`
            );
            if (!parsed) continue;

            periodName = parsed.period || periodName;

            const prevGroup = groupsMap.get(parsed.group.id);
            groupsMap.set(parsed.group.id, {
                id: parsed.group.id,
                tutorName: parsed.group.tutorName ?? prevGroup?.tutorName ?? null
            });

            for (const t of parsed.teachers) {
                if (!Number.isInteger(t.id) || t.id <= 0 || t.id > 999 || !t.name) continue;
                const prev = teachersMap.get(t.id);
                if (!prev || t.name.length > prev.name.length) {
                    teachersMap.set(t.id, { id: t.id, name: t.name });
                }
            }

            for (const sub of parsed.subjects) {
                const code = normalizeSubjectCode(sub.code);
                if (!code || !hasMeaningfulSubjectTitle(sub.name)) continue;
                const catalogEntry = lookupSubjectEntry(catalog, code, parsed.group.id);
                const name = catalogEntry ? catalogEntry.fullName : sub.name;
                const prev = subjectsMap.get(code);
                if (!prev || name.length > prev.name.length) {
                    subjectsMap.set(code, { code, name });
                }
            }

            for (const s of parsed.sessions) {
                if (!s.groupId) continue;

                const isRecess = s.status === 'RECESS';
                const isEmpty = !isRecess && (s.status === 'EMPTY' || s.subjectCode === '');
                const code = (isRecess || isEmpty) ? '' : normalizeSubjectCode(s.subjectCode);
                const validTeacher = Number.isInteger(s.teacherId) && s.teacherId > 0 && s.teacherId <= 999;

                if (!isRecess && !isEmpty && code && !subjectsMap.has(code)) {
                    const catalogEntry = lookupSubjectEntry(catalog, code, s.groupId);

                    if (catalogEntry) {
                        subjectsMap.set(code, { code, name: catalogEntry.fullName });
                    }
                }

                sessions.push({
                    ...s,
                    subjectCode: (isRecess || isEmpty) ? '' : code,
                    teacherId: validTeacher ? s.teacherId : null,
                    room: extractRoomNumber(s.room),
                    status: isRecess ? 'RECESS' : (isEmpty ? 'EMPTY' : (s.status || 'NEEDS_REVIEW'))
                });
            }
        }
    } finally {
        if (ocrWorker) {
            await ocrWorker.terminate();
        }
    }

    return {
        period: periodName,
        groups: Array.from(groupsMap.values()),
        teachers: Array.from(teachersMap.values()),
        subjects: Array.from(subjectsMap.values()),
        sessions,
        warnings,
        nullReasons
    };
}