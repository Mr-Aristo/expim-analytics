FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /repo
COPY . .
RUN dotnet test tests/Expim.Tests -c Release \
 && dotnet publish src/Expim.Web -c Release -o /out

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /out .
RUN mkdir /data && chown $APP_UID /data
USER $APP_UID
ENV DataFolder=/data
EXPOSE 8080
ENTRYPOINT ["dotnet", "Expim.Web.dll"]
