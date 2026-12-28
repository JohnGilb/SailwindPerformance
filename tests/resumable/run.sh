# The tests, with the kind of Mono the game has (any Unity editor brings one; .NET itself would not let a copy use private things).
# run.sh        rewrites awkward methods and runs them whole and in pieces
# run.sh mods   writes IslandBuildList.cs from the installed island mods, and has their copies compiled
cd "$(dirname "$0")" && dotnet build -c Release -v q 2>&1 | grep -E 'error|warning CS'
"$(ls -d "/c/Program Files/Unity/Hub/Editor/"*/Editor/Data/MonoBleedingEdge/bin/mono.exe | head -1)" bin/Release/net48/resumable.exe "$@"
