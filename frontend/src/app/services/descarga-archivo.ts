/**
 * Shared by the superadmin export screens (F4 logs de acceso, F5 auditoría; odd/tasks/seguridad.md T3b, T4):
 * save a server-generated file and read the JSON message of an error whose body is a Blob
 * (responseType 'blob').
 */
export function descargarArchivo(archivo: Blob, nombre: string): void {
  const url = URL.createObjectURL(archivo);
  const link = document.createElement('a');
  link.href = url;
  link.download = nombre;
  link.style.display = 'none';
  document.body.appendChild(link);
  link.click();
  document.body.removeChild(link);
  URL.revokeObjectURL(url);
}

/** JSON "message" of an HTTP error (Blob or parsed body), or undefined when it is not readable JSON. */
export async function mensajeDeErrorBlob(err: any): Promise<string | undefined> {
  const cuerpo = err?.error;
  if (!(cuerpo instanceof Blob)) {
    return typeof cuerpo?.message === 'string' ? cuerpo.message : undefined;
  }

  try {
    const mensaje = JSON.parse(await leerTexto(cuerpo))?.message;
    return typeof mensaje === 'string' && mensaje ? mensaje : undefined;
  } catch {
    return undefined;
  }
}

/** Blob text via FileReader (available in every browser and in the jsdom test environment). */
function leerTexto(cuerpo: Blob): Promise<string> {
  return new Promise((resolve, reject) => {
    const lector = new FileReader();
    lector.onload = () => resolve(String(lector.result ?? ''));
    lector.onerror = () => reject(lector.error);
    lector.readAsText(cuerpo);
  });
}
