#!/usr/bin/env bash
# Hace y comprueba lo nativo de un RID, en el sistema de ese RID:
#   1. TekiumDB.Tool.<rid>, con tkdb compilado con Native AOT;
#   2. lo instala como lo haría un usuario (dotnet tool install) y exige que se haya elegido ese RID;
#   3. lo ejecuta contra los archivos de referencia de tests/TekiumDB.Core.Tests/Format/Golden;
#   4. publica y ejecuta el smoke de AOT para el mismo RID;
#   5. si se le da un directorio, deja ahí tkdb-<versión>-<rid>.tar.gz (.zip en Windows) para el Release.
# Uso: scripts/pack-tool.sh <rid> <versión> <directorio de paquetes> [directorio de archivos]
set -euo pipefail

rid=$1
version=$2
packages=$(mkdir -p "$3" && cd "$3" && pwd)
archives=${4:+$(mkdir -p "$4" && cd "$4" && pwd)}

cd "$(dirname "$0")/.."
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT

# Con Xcode 15 y 16 el SDK enlaza con el linker viejo (-ld_classic), que en osx-x64 rechaza un puntero sin
# alinear de libSystem.Net.Security.Native: el smoke de AOT no enlaza. Con el nuevo enlaza, y desde Xcode 17
# el SDK ya lo usa. Se usa el mismo para tkdb y para el smoke.
native=()
case "$rid" in osx-*) native=(-p:UseLdClassicXCodeLinker=false) ;; esac

dotnet pack src/TekiumDB.Cli -c Release -r "$rid" -p:Version="$version" ${native[@]+"${native[@]}"} -o "$packages"

# El paquete que apunta a los RID sólo hace falta para instalar aquí: el que se publica lo hace el job de Linux.
dotnet pack src/TekiumDB.Cli -c Release -p:Version="$version" -o "$work/pointer"
dotnet tool install TekiumDB.Tool --version "$version" --tool-path "$work/tools" \
  --add-source "$packages" --add-source "$work/pointer"

installed="$work/tools/.store/tekiumdb.tool/$version/tekiumdb.tool.$rid"
if [[ ! -d "$installed" ]]; then
  echo "dotnet tool install no eligió $rid:" >&2
  ls "$work/tools/.store/tekiumdb.tool/$version" >&2
  exit 1
fi

tkdb="$work/tools/tkdb"
[[ -f "$tkdb.cmd" ]] && tkdb="$tkdb.cmd"   # En Windows el lanzador de una herramienta nativa es un .cmd.
golden=tests/TekiumDB.Core.Tests/Format/Golden
"$tkdb" info "$golden/v2-encrypted.tkdb"
"$tkdb" check "$golden/v2-plain.tkdb" | tee "$work/check.txt"
grep -q "Nothing wrong was found." "$work/check.txt"

dotnet publish tests/TekiumDB.AotSmoke -c Release -r "$rid" ${native[@]+"${native[@]}"} -o "$work/aot"
"$work/aot/TekiumDB.AotSmoke"

if [[ -n "$archives" ]]; then
  name="tkdb-$version-$rid"
  mkdir "$work/$name"
  executable=tkdb
  [[ "$rid" == win-* ]] && executable=tkdb.exe
  cp "src/TekiumDB.Cli/bin/Release/net11.0/$rid/publish/$executable" LICENSE "$work/$name/"
  case "$rid" in
    linux-x64 | linux-arm64)
      echo "glibc mínima: $(objdump -T "$work/$name/tkdb" | grep -o 'GLIBC_[0-9.]*' | sort -V | tail -1)" ;;
  esac
  if [[ "$rid" == win-* ]]; then
    (cd "$work" && powershell -NoProfile -Command "Compress-Archive -Path '$name' -DestinationPath '$name.zip'")
    mv "$work/$name.zip" "$archives/"
  else
    tar -czf "$archives/$name.tar.gz" -C "$work" "$name"
  fi
fi
