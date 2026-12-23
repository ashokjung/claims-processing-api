# Shortcuts for everyday work. Run "make" to list them.
.DEFAULT_GOAL := help

SOLUTION := ClaimsProcessing.slnx
# The address in launchSettings.json. Keep the port in docker-compose.yml the same.
URL      := $(shell sed -n 's/.*"applicationUrl": "\([^";]*\).*/\1/p' src/Claims.API/Properties/launchSettings.json)
USER_ID  ?= processor-1
ROLE     ?= CLAIMS_PROCESSOR
BRANCH   ?= LDN01

# Tests run without coverage by default. "make coverage" turns it on.
NO_COVERAGE := -p:RunSettingsFilePath=

.PHONY: help init up down restart ps logs infra run migrate build format format-check \
        test test-unit test-integration coverage smoke token swagger clean

help: ## List the commands
	@awk -F ':.*## ' '/^[a-z-]+:.*## / { printf "  make %-18s %s\n", $$1, $$2 }' Makefile

init: ## Create .env with random local secrets (never overwrites)
	@test -f .env || scripts/init-dev.sh >&2

up: init ## Build and start everything in Docker, and wait until it runs
	docker compose up -d --build
	@for i in $$(seq 60); do \
	  curl -sf -m 2 $(URL)/health/ready > /dev/null && echo "Ready: $(URL)/swagger" && exit 0; \
	  sleep 1; \
	done; echo "The API is not ready after 60 seconds. See: make logs" >&2; exit 1

down: ## Stop everything in Docker and keep the data
	docker compose down

restart: down up ## Stop, rebuild and start again

ps: ## Show the state of the containers
	docker compose ps -a

logs: ## Follow the API logs (Ctrl+C to leave)
	docker compose logs -f api

infra: init ## Start only the database, RabbitMQ and Redis, and stop the Docker API
	docker compose stop api
	docker compose up -d --wait postgres rabbitmq redis

migrate: infra ## Apply database migrations from source
	scripts/run-api.sh --migrate

run: migrate ## Run the API from source instead of in Docker
	scripts/run-api.sh

build: ## Build the solution
	dotnet build $(SOLUTION)

format: ## Fix code style
	dotnet format $(SOLUTION)

format-check: ## Check code style without changing files
	dotnet format $(SOLUTION) --verify-no-changes

test: ## Run all tests (needs Docker)
	dotnet test $(SOLUTION) $(NO_COVERAGE)

test-unit: ## Run the unit tests (no Docker)
	dotnet test tests/Claims.UnitTests $(NO_COVERAGE)

test-integration: ## Run the integration tests (needs Docker)
	dotnet test tests/Claims.IntegrationTests $(NO_COVERAGE)

coverage: ## Run all tests and collect coverage, as CI does
	dotnet test $(SOLUTION)

smoke: ## Walk one claim to settlement against the running API
	scripts/smoke-test.sh $(URL)

token: init ## Print a token: make token USER_ID=approver-1 ROLE=APPROVER
	@scripts/dev-token.sh "$(USER_ID)" "$(ROLE)" "$(BRANCH)"

swagger: ## Open Swagger in the browser (macOS)
	open $(URL)/swagger

clean: ## Delete build output
	dotnet clean $(SOLUTION)
