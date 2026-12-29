// The user's time zone for NetWasm.UI: the "nwui.time" module (NetWasm.UI.Dom.IUserTimeHost), behind UserTime.
//
// Only that class reaches this module's import, so the build bundles it into apps that use it, and no other app carries it.

// Minutes ahead of UTC at that time, so on the right side of a daylight saving change. Whole ones, as .NET's offsets are:
// before standard time, a place's own time was some seconds off.
export function offsetMinutes(unixMilliseconds) {
  return Math.round(-new Date(unixMilliseconds).getTimezoneOffset());
}
