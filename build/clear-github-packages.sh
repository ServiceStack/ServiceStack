#!/bin/bash
# Remove the version to get the Package Id, e.g. ServiceStack.Text.10.6.1.nupkg => ServiceStack.Text
ls -1 | sed -nE 's/\.[0-9]+\.[0-9]+\.[0-9]+(\.[0-9]+)?(-[0-9A-Za-z.-]+)?\.nupkg$//p' | while read -r line
do 
  echo ${line}
  gh api --method DELETE -H "Accept: application/vnd.github+json" /orgs/ServiceStack/packages/nuget/${line}
done
echo "Clean complete!"