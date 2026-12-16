// Saves a file produced on the server (an export) through the browser's normal download, in every edition.
// The bytes arrive as a Blazor stream reference, so no extra endpoint or authentication is involved.

export async function downloadFile(fileName, contentType, streamRef) {
    const buffer = await streamRef.arrayBuffer();
    const url = URL.createObjectURL(new Blob([buffer], { type: contentType }));
    const link = document.createElement('a');
    link.href = url;
    link.download = fileName;
    document.body.appendChild(link);
    link.click();
    link.remove();
    setTimeout(() => URL.revokeObjectURL(url), 30000);
}
