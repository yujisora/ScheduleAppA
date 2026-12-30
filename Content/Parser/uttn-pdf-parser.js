import * as pdfjsLib from 'https://cdn.jsdelivr.net/npm/pdfjs-dist@4.10.38/build/pdf.min.mjs';

pdfjsLib.GlobalWorkerOptions.workerSrc =
  'https://cdn.jsdelivr.net/npm/pdfjs-dist@4.10.38/build/pdf.worker.min.mjs';

const DAY_HEADERS = [
  { day: 1, label: 'lunes' },
  { day: 2, label: 'martes' },
  { day: 3, label: 'miércoles' },
  { day: 4, label: 'jueves' },
  { day: 5, label: 'viernes' }
];

function cleanText(text) {
  return (text || '').replace(/\s+/g, ' ').trim();
}

function normalizeTime(raw) {
  const m = (raw || '').trim().match(/^(\d{1,2}):(\d{2})$/);
  if (!m) return null;
  const h = m[1].padStart(2, '0');
  return `${h}:${m[2]}:00`;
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

function parsePage(items, warnings, pageNum) {
  const rows = groupItemsByRow(items);
  const fullLines = rows.map(r => ({
    y: r.y,
    text: cleanText(r.items.map(i => i.str).join(' '))
  }));

  // Period header
  const periodLine = fullLines.find(l => /SEPTIEMBRE|ENERO|MAYO/i.test(l.text));
  const period = periodLine ? periodLine.text : 'SEPTIEMBRE DICIEMBRE 2026';

  // Group ID
  let groupId = '';
  for (const l of fullLines) {
    const m = l.text.match(/Grupo:\s*([A-Z0-9]+)/i);
    if (m) {
      groupId = m[1].toUpperCase();
      break;
    }
  }
  if (!groupId) {
    warnings.push(`Page ${pageNum}: missing Group ID.`);
    return null;
  }

  // Tutor name
  let tutorName = '';
  for (const l of fullLines) {
    const m = l.text.match(/Tutor:\s*(.+)$/i);
    if (m) {
      tutorName = cleanText(m[1]);
      break;
    }
  }

  // 1. Deduplicate day column X anchors (1 = Mon .. 5 = Fri)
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

  // 2. Collect time labels and cluster Y top-to-bottom (descending in PDF space)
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

  // Legends (teachers and subjects)
  const teachers = [];
  const subjects = [];
  const profHeader = fullLines.find(l => /^Profesores:/i.test(l.text));
  const asigHeader = fullLines.find(l => /^Asignaturas:/i.test(l.text));
  const footerLine = fullLines.find(l => /\d{1,2}\/\d{1,2}\/\d{4}/.test(l.text));

  const legendTop = profHeader ? profHeader.y : 0;
  const legendBottom = footerLine ? footerLine.y : -9999;

  const legendRows = rows.filter(r => r.y < legendTop - 2 && r.y > legendBottom + 2);
  let currentTeacher = null;
  let currentSubject = null;

  for (const r of legendRows) {
    const line = cleanText(r.items.map(i => i.str).join(' '));
    if (!line || /^Asignaturas:/i.test(line)) continue;

    const isAfterAsig = asigHeader && r.y < asigHeader.y;
    if (!isAfterAsig) {
      const m = line.match(/^(\d{1,3})\s+(.+)$/);
      if (m) {
        currentTeacher = { id: parseInt(m[1], 10), name: cleanText(m[2]) };
        teachers.push(currentTeacher);
      } else if (currentTeacher) {
        currentTeacher.name = cleanText(`${currentTeacher.name} ${line}`);
      }
    } else {
      const m = line.match(/^([A-Z0-9]{3,10})\s+(.+)$/);
      if (m) {
        currentSubject = { code: m[1].toUpperCase(), name: cleanText(m[2]) };
        subjects.push(currentSubject);
      } else if (currentSubject) {
        currentSubject.name = cleanText(`${currentSubject.name} ${line}`);
      }
    }
  }

  // 3. Extract sessions using actual row Y bands between consecutive time labels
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

        if (!cellText) continue;

        const teacherMatch = cellText.match(/\((\d{1,3})\)/);
        const roomMatch = cellText.match(/\b(AUL(?:A)?\s*\d{1,3})\b/i);
        const tokens = cellText.match(/\b[A-Z]{2,5}[A-Z0-9]{1,5}\b/g) || [];
        const subjectCode = tokens.find(tok => {
          const u = tok.toUpperCase();
          if (u.startsWith('AUL')) return false;
          return legendCodes.size === 0 || legendCodes.has(u);
        }) || tokens.find(tok => !tok.toUpperCase().startsWith('AUL'));

        if (teacherMatch && subjectCode) {
          sessions.push({
            groupId,
            dayOfWeek: day,
            startTime,
            endTime,
            subjectCode: subjectCode.toUpperCase(),
            teacherId: parseInt(teacherMatch[1], 10),
            room: roomMatch ? roomMatch[1].replace(/\s+/g, '').toUpperCase() : 'TBD'
          });
        }
      }
    }
  } else {
    warnings.push(
      `Page ${pageNum} (${groupId}): grid mismatch (days=${dayAnchors.length}, times=${timeSlots.length}).`
    );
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
  const buffer = await file.arrayBuffer();
  const pdf = await pdfjsLib.getDocument({ data: buffer }).promise;

  const warnings = [];
  const groupsMap = new Map();
  const teachersMap = new Map();
  const subjectsMap = new Map();
  const sessions = [];
  let periodName = 'SEPTIEMBRE DICIEMBRE 2026';

  for (let p = 1; p <= pdf.numPages; p++) {
    if (onProgress) onProgress(p, pdf.numPages);
    const page = await pdf.getPage(p);
    const content = await page.getTextContent();
    const parsed = parsePage(content.items, warnings, p);
    if (!parsed) continue;

    periodName = parsed.period || periodName;
    groupsMap.set(parsed.group.id, parsed.group);

    for (const t of parsed.teachers) {
      if (!teachersMap.has(t.id)) teachersMap.set(t.id, t);
    }
    for (const sub of parsed.subjects) {
      if (!subjectsMap.has(sub.code)) subjectsMap.set(sub.code, sub);
    }
    sessions.push(...parsed.sessions);
  }

  return {
    period: periodName,
    groups: Array.from(groupsMap.values()),
    teachers: Array.from(teachersMap.values()),
    subjects: Array.from(subjectsMap.values()),
    sessions,
    warnings
  };
}