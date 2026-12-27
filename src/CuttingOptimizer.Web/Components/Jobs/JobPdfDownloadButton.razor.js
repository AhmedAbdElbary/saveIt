const DEFAULT_DOWNLOAD_TIMEOUT_MS = 30_000;
const activeDownloads = new Map();

export async function downloadJobReportPdf(jobId, timeoutMs = DEFAULT_DOWNLOAD_TIMEOUT_MS, requestId = null) {
    if (typeof jobId !== "string" || jobId.trim().length === 0) {
        return {
            ok: false,
            status: 0,
            title: "Invalid job ID",
            detail: "The job identifier is missing or invalid. No file download was started.",
            errorCode: "invalid_job_id",
            fileName: null,
            sizeBytes: 0
        };
    }

    const normalizedJobId = jobId.trim();
    const url = `/api/v1/jobs/${encodeURIComponent(normalizedJobId)}/report.pdf`;
    const effectiveTimeoutMs = typeof timeoutMs === "number" && Number.isFinite(timeoutMs) && timeoutMs > 0
        ? timeoutMs
        : DEFAULT_DOWNLOAD_TIMEOUT_MS;
    const abortController = new AbortController();
    const downloadState = {
        controller: abortController,
        timedOut: false,
        cancelled: false
    };
    const trackedRequestId = typeof requestId === "string" && requestId.length > 0 ? requestId : null;
    if (trackedRequestId !== null) {
        activeDownloads.set(trackedRequestId, downloadState);
    }

    const timeoutId = window.setTimeout(() => {
        downloadState.timedOut = true;
        abortController.abort();
    }, effectiveTimeoutMs);

    let response;
    let blob;

    try {
        try {
            response = await fetch(url, {
                method: "GET",
                credentials: "same-origin",
                cache: "no-store",
                signal: abortController.signal,
                headers: {
                    Accept: "application/pdf, application/problem+json"
                }
            });
        } catch {
            if (downloadState.cancelled) {
                return createCancelledFailure();
            }

            if (downloadState.timedOut) {
                return createTimeoutFailure();
            }

            return {
                ok: false,
                status: 0,
                title: "Network error",
                detail: "A network error prevented downloading the PDF cut sheet. No file download was confirmed.",
                errorCode: "network_error",
                fileName: null,
                sizeBytes: 0
            };
        }

        if (downloadState.cancelled) {
            return createCancelledFailure();
        }

        if (!response.ok) {
            return await readProblemFailure(response, () => downloadState.timedOut, () => downloadState.cancelled);
        }

        const rawContentType = response.headers.get("content-type") ?? "";
        const mediaType = rawContentType.split(";")[0].trim().toLowerCase();
        if (mediaType !== "application/pdf") {
            return {
                ok: false,
                status: response.status,
                title: "Unexpected response type",
                detail: "The server did not return a PDF document (expected application/pdf). No file download was started.",
                errorCode: "invalid_content_type",
                fileName: null,
                sizeBytes: 0
            };
        }

        try {
            blob = await response.blob();
        } catch {
            if (downloadState.cancelled) {
                return createCancelledFailure();
            }

            if (downloadState.timedOut) {
                return createTimeoutFailure();
            }

            return {
                ok: false,
                status: response.status,
                title: "Download interrupted",
                detail: "Could not read the PDF response body. No file download was confirmed.",
                errorCode: "body_read_error",
                fileName: null,
                sizeBytes: 0
            };
        }

        if (downloadState.cancelled) {
            return createCancelledFailure();
        }

        if (downloadState.timedOut) {
            return createTimeoutFailure();
        }

        if (!blob || blob.size === 0) {
            return {
                ok: false,
                status: response.status,
                title: "Empty PDF response",
                detail: "The server returned an empty PDF response. No file download was started.",
                errorCode: "empty_pdf",
                fileName: null,
                sizeBytes: 0
            };
        }

        if (!(await hasPdfSignature(blob))) {
            return {
                ok: false,
                status: response.status,
                title: "Invalid PDF document",
                detail: "The server response did not start with a valid PDF header. No file download was started.",
                errorCode: "invalid_pdf_signature",
                fileName: null,
                sizeBytes: 0
            };
        }

        if (downloadState.cancelled) {
            return createCancelledFailure();
        }
    } finally {
        window.clearTimeout(timeoutId);
        if (trackedRequestId !== null) {
            activeDownloads.delete(trackedRequestId);
        }
    }

    const fallbackFileName = `cut-sheet-${normalizedJobId}.pdf`;
    const fileName = parseDownloadFileName(response.headers.get("content-disposition"), fallbackFileName);
    const pdfBlob = blob.type === "application/pdf" ? blob : new Blob([blob], { type: "application/pdf" });
    const objectUrl = URL.createObjectURL(pdfBlob);
    const link = document.createElement("a");

    link.href = objectUrl;
    link.download = fileName;
    link.rel = "noopener";
    link.style.display = "none";
    document.body.appendChild(link);

    try {
        link.click();
    } finally {
        link.remove();
        window.setTimeout(() => {
            URL.revokeObjectURL(objectUrl);
        }, 1000);
    }

    return {
        ok: true,
        status: response.status,
        title: null,
        detail: null,
        errorCode: null,
        fileName,
        sizeBytes: pdfBlob.size
    };
}

export function abortJobReportPdf(requestId) {
    if (typeof requestId !== "string" || requestId.length === 0) {
        return;
    }

    const downloadState = activeDownloads.get(requestId);
    if (!downloadState) {
        return;
    }

    downloadState.cancelled = true;
    activeDownloads.delete(requestId);
    downloadState.controller.abort();
}

export function restoreFocusIfLost(elementId) {
    const active = document.activeElement;
    if (!active || active === document.body) {
        document.getElementById(elementId)?.focus({ preventScroll: true });
    }
}

function createTimeoutFailure() {
    return {
        ok: false,
        status: 504,
        title: "Download timed out",
        detail: "Downloading the PDF cut sheet timed out before completing. No file download was confirmed.",
        errorCode: "download_timeout",
        fileName: null,
        sizeBytes: 0
    };
}

function createCancelledFailure() {
    return {
        ok: false,
        status: 0,
        title: "Download cancelled",
        detail: "The PDF cut sheet download was cancelled before completing. No file download was started.",
        errorCode: "download_cancelled",
        fileName: null,
        sizeBytes: 0
    };
}

async function readProblemFailure(response, isTimedOut, isCancelled) {
    const fallbackTitle = response.statusText && response.statusText.trim().length > 0
        ? response.statusText.trim()
        : "PDF download failed";
    const fallbackDetail = `The server returned HTTP ${response.status} while preparing the PDF cut sheet. No file download was started.`;

    let text = "";
    try {
        text = await response.text();
    } catch {
        if (isCancelled()) {
            return createCancelledFailure();
        }

        if (isTimedOut()) {
            return createTimeoutFailure();
        }

        return {
            ok: false,
            status: response.status,
            title: fallbackTitle,
            detail: fallbackDetail,
            errorCode: null,
            fileName: null,
            sizeBytes: 0
        };
    }

    if (isCancelled()) {
        return createCancelledFailure();
    }

    if (isTimedOut()) {
        return createTimeoutFailure();
    }

    if (text.trim().length > 0) {
        try {
            const parsed = JSON.parse(text);
            if (parsed && typeof parsed === "object" && !Array.isArray(parsed)) {
                const title = typeof parsed.title === "string" && parsed.title.trim().length > 0
                    ? parsed.title.trim()
                    : fallbackTitle;
                const detail = typeof parsed.detail === "string" && parsed.detail.trim().length > 0
                    ? parsed.detail.trim()
                    : fallbackDetail;
                const errorCode = typeof parsed.errorCode === "string" && parsed.errorCode.trim().length > 0
                    ? parsed.errorCode.trim()
                    : null;

                return {
                    ok: false,
                    status: response.status,
                    title,
                    detail,
                    errorCode,
                    fileName: null,
                    sizeBytes: 0
                };
            }
        } catch {
            // Non-JSON error bodies (such as HTML proxy pages) are intentionally not echoed into the UI.
        }
    }

    return {
        ok: false,
        status: response.status,
        title: fallbackTitle,
        detail: fallbackDetail,
        errorCode: null,
        fileName: null,
        sizeBytes: 0
    };
}

async function hasPdfSignature(blob) {
    if (blob.size < 5) {
        return false;
    }

    try {
        const headerBytes = new Uint8Array(await blob.slice(0, 5).arrayBuffer());
        return headerBytes[0] === 0x25 // %
            && headerBytes[1] === 0x50 // P
            && headerBytes[2] === 0x44 // D
            && headerBytes[3] === 0x46 // F
            && headerBytes[4] === 0x2D; // -
    } catch {
        return false;
    }
}

function parseDownloadFileName(contentDisposition, fallbackFileName) {
    if (typeof contentDisposition !== "string" || contentDisposition.trim().length === 0) {
        return fallbackFileName;
    }

    let rawName = null;
    const utf8Match = contentDisposition.match(/filename\*\s*=\s*(?:UTF-8''|utf-8'')([^;]+)/i);
    if (utf8Match && utf8Match[1]) {
        try {
            rawName = decodeURIComponent(utf8Match[1].trim().replace(/^"(.*)"$/, "$1"));
        } catch {
            rawName = null;
        }
    }

    if (!rawName) {
        const quotedMatch = contentDisposition.match(/filename\s*=\s*"([^"]+)"/i);
        if (quotedMatch && quotedMatch[1]) {
            rawName = quotedMatch[1];
        } else {
            const plainMatch = contentDisposition.match(/filename\s*=\s*([^;\s]+)/i);
            if (plainMatch && plainMatch[1]) {
                rawName = plainMatch[1];
            }
        }
    }

    if (!rawName) {
        return fallbackFileName;
    }

    const sanitized = rawName
        .split(/[\\/]/)
        .pop()
        ?.replace(/[\u0000-\u001F\u007F]/g, "")
        .trim();

    if (!sanitized || sanitized === "." || sanitized === "..") {
        return fallbackFileName;
    }

    return sanitized;
}
