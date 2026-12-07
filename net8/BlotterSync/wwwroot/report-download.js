export async function saveDownload(response, filename) {
  const blob = await response.blob();
  const link = document.createElement("a");
  const url = URL.createObjectURL(blob);
  try {
    Object.assign(link, { href: url, download: filename });
    document.body.append(link);
    link.click();
  } finally {
    link.remove();
    setTimeout(() => URL.revokeObjectURL(url), 1000);
  }
}
