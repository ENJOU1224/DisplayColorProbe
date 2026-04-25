PROJECT := DisplayColorProbe.csproj
RUNTIME := win-x64
CONFIG := Release
PUBLISH_DIR := bin/$(CONFIG)/net8.0-windows/$(RUNTIME)/publish

.PHONY: restore build publish clean

restore:
	dotnet restore $(PROJECT)

build:
	dotnet build $(PROJECT) -c $(CONFIG)

publish:
	dotnet publish $(PROJECT) -c $(CONFIG) -r $(RUNTIME) --self-contained true -p:PublishSingleFile=true

clean:
	dotnet clean $(PROJECT) -c $(CONFIG)
	rm -rf bin obj
